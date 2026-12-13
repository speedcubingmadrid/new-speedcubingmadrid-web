using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.SelfService;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Privacy;

/// <summary>Pure date rules of the retention jobs (unit tested).</summary>
internal static class RetentionRules
{
    /// <summary>Calendar-year cutoff: periods that ended before this instant are old enough.</summary>
    public static DateTimeOffset ExMemberCutoff(DateTimeOffset now, int years) => now.AddYears(-Math.Max(1, years));

    public static DateTimeOffset InactiveCutoff(DateTimeOffset now, int years) => now.AddYears(-Math.Max(1, years));

    /// <summary>A warning counts only when it was sent after the account's last activity (a person who came back and left again is warned again).</summary>
    public static bool WarningStillValid(DateTimeOffset notifiedAt, DateTimeOffset lastActivity) => notifiedAt > lastActivity;

    public static bool GraceOver(DateTimeOffset notifiedAt, DateTimeOffset now, int graceDays) => now - notifiedAt >= TimeSpan.FromDays(Math.Max(1, graceDays));
}

/// <summary>
/// The retention job of Membership (<see cref="IPrivacyJobs"/>): ex-members anonymised years after their last period ended, and
/// (off by default) inactive non-member accounts warned and then erased. Idempotent, capped per run, never logs personal data
/// (counts only) and supports a dry run. Accounts with a web role, an open period or a live subscription are never touched.
/// </summary>
internal sealed partial class RetentionService(
    MembershipDbContext db,
    IIdentityPrivacyApi identityPrivacy,
    IIdentityApi identity,
    AccountErasureService erasure,
    IEmailService email,
    IOptions<PrivacyOptions> options,
    IOptions<AppOptions> app,
    TimeProvider time,
    ILogger<RetentionService> logger) : IPrivacyJobs
{
    private const int InactiveScanLimit = 2000;

    public async Task<RetentionRunResult> RunRetentionAsync(CancellationToken cancellationToken = default)
    {
        var exMembers = await AnonymiseExMembersAsync(cancellationToken);
        var (deactivationWarned, deactivated) = await HandleDeactivationAsync(cancellationToken);
        var (warned, erased) = await HandleInactiveAsync(cancellationToken);
        return new RetentionRunResult(exMembers, warned, erased, deactivationWarned, deactivated);
    }

    internal async Task<int> AnonymiseExMembersAsync(CancellationToken ct)
    {
        var settings = options.Value.Retention.ExMembers;
        if (!settings.Enabled)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var cutoff = RetentionRules.ExMemberCutoff(now, settings.Years);

        // Last period ended before the cutoff and no period reaches past it: the whole history is old enough.
        var candidates = await db.Periods.AsNoTracking()
            .GroupBy(p => p.AccountId)
            .Where(g => g.Max(p => p.EndsAt) < cutoff)
            .Select(g => g.Key)
            .ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return 0;
        }

        var done = (await db.RetentionNotices.AsNoTracking()
                .Where(n => n.Kind == RetentionKinds.Erased && candidates.Contains(n.AccountId))
                .Select(n => n.AccountId)
                .ToListAsync(ct))
            .ToHashSet();
        var pending = candidates.Where(id => !done.Contains(id)).ToList();
        if (pending.Count == 0)
        {
            return 0;
        }

        var liveSubscriptions = (await db.Subscriptions.AsNoTracking()
                .Where(s => pending.Contains(s.AccountId) && s.Status != "canceled" && s.Status != "incomplete_expired" && s.Status != "incomplete")
                .Select(s => s.AccountId)
                .ToListAsync(ct))
            .ToHashSet();
        var states = await identityPrivacy.GetPrivacyStatesAsync(pending, ct);

        var eligible = pending
            .Where(id => !liveSubscriptions.Contains(id) && states.TryGetValue(id, out var state) && !state.HasRoles)
            .Take(Math.Max(1, settings.MaxPerRun))
            .ToList();

        if (settings.DryRun)
        {
            LogExMembersDryRun(eligible.Count);
            return eligible.Count;
        }

        var erased = 0;
        foreach (var id in eligible)
        {
            var report = await erasure.EraseAsync(id, ErasureSources.RetentionExMember, null, ct);
            if (report.Identity == IdentityErasureOutcome.Erased)
            {
                erased++;
            }
        }

        if (eligible.Count > 0)
        {
            LogExMembers(erased, settings.Years);
        }

        return erased;
    }

    /// <summary>
    /// A year without signing in (board decision 2026-12-12): the account is warned, and deactivated by Identity when the grace
    /// period passes without a sign-in or a reactivation. Accounts already old enough for the erasure rule are left to it.
    /// </summary>
    internal async Task<(int Warned, int Deactivated)> HandleDeactivationAsync(CancellationToken ct)
    {
        var settings = options.Value.Retention.InactiveAccounts;
        if (!settings.Enabled)
        {
            return (0, 0);
        }

        var now = time.GetUtcNow();
        var eraseCutoff = RetentionRules.InactiveCutoff(now, settings.Years);
        var (candidates, states) = await InactiveCandidatesAsync(RetentionRules.InactiveCutoff(now, settings.DeactivateAfterYears), ct);
        if (candidates.Count == 0)
        {
            return (0, 0);
        }

        var notices = (await db.RetentionNotices
                .Where(n => n.Kind == RetentionKinds.DeactivationNotice && candidates.Contains(n.AccountId))
                .ToListAsync(ct))
            .ToDictionary(n => n.AccountId);

        var toWarn = new List<Guid>();
        var toDeactivate = new List<Guid>();
        foreach (var id in candidates)
        {
            var state = states[id];
            var lastActivity = state.LastSignInAt ?? state.CreatedAt;
            if (state.IsDeactivated || lastActivity < eraseCutoff)
            {
                continue;
            }

            if (notices.TryGetValue(id, out var notice) && RetentionRules.WarningStillValid(notice.NotifiedAt, lastActivity))
            {
                if (RetentionRules.GraceOver(notice.NotifiedAt, now, settings.DeactivateGraceDays))
                {
                    toDeactivate.Add(id);
                }
            }
            else
            {
                toWarn.Add(id);
            }
        }

        var cap = Math.Max(1, settings.MaxPerRun);
        toWarn = [.. toWarn.Take(cap)];
        toDeactivate = [.. toDeactivate.Take(cap)];
        if (settings.DryRun)
        {
            LogDeactivationDryRun(toWarn.Count, toDeactivate.Count);
            return (toWarn.Count, toDeactivate.Count);
        }

        foreach (var id in toWarn)
        {
            if (notices.TryGetValue(id, out var stale))
            {
                db.RetentionNotices.Remove(stale); // came back after the old notice: warn again
            }

            var notice = new RetentionNotice { Id = Guid.CreateVersion7(), AccountId = id, Kind = RetentionKinds.DeactivationNotice, NotifiedAt = now };
            db.RetentionNotices.Add(notice);
            await db.SaveChangesAsync(ct);
            await SendDeactivationNoticeAsync(id, notice.Id, now.AddDays(Math.Max(1, settings.DeactivateGraceDays)), ct);
        }

        var deactivated = 0;
        foreach (var id in toDeactivate)
        {
            if (await identityPrivacy.DeactivateForInactivityAsync(id, ct))
            {
                deactivated++;
            }
        }

        if (toWarn.Count + deactivated > 0)
        {
            LogDeactivation(toWarn.Count, deactivated);
        }

        return (toWarn.Count, deactivated);
    }

    /// <summary>Non-erased accounts inactive since <paramref name="cutoff"/> with no membership data and no web role.</summary>
    private async Task<(List<Guid> Candidates, IReadOnlyDictionary<Guid, AccountPrivacyState> States)> InactiveCandidatesAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var inactive = await identityPrivacy.FindInactiveAccountsAsync(cutoff, InactiveScanLimit, ct);
        if (inactive.Count == 0)
        {
            return ([], new Dictionary<Guid, AccountPrivacyState>());
        }

        // Members and ex-members follow the ex-member rule, not this one.
        var withMembershipData = (await db.Periods.AsNoTracking().Where(p => inactive.Contains(p.AccountId)).Select(p => p.AccountId).Distinct().ToListAsync(ct))
            .Concat(await db.Payments.AsNoTracking().Where(p => inactive.Contains(p.AccountId)).Select(p => p.AccountId).Distinct().ToListAsync(ct))
            .Concat(await db.Subscriptions.AsNoTracking().Where(s => inactive.Contains(s.AccountId)).Select(s => s.AccountId).Distinct().ToListAsync(ct))
            .ToHashSet();
        var withoutMembership = inactive.Where(id => !withMembershipData.Contains(id)).ToList();
        if (withoutMembership.Count == 0)
        {
            return ([], new Dictionary<Guid, AccountPrivacyState>());
        }

        var states = await identityPrivacy.GetPrivacyStatesAsync(withoutMembership, ct);
        return ([.. withoutMembership.Where(id => states.TryGetValue(id, out var s) && !s.HasRoles)], states);
    }

    private async Task SendDeactivationNoticeAsync(Guid accountId, Guid noticeId, DateTimeOffset deactivateOn, CancellationToken ct)
    {
        var info = await identity.GetMailInfoAsync(accountId, ct);
        if (info is not { Email: { Length: > 0 } address })
        {
            return;
        }

        await email.EnqueueAsync(
            new TemplatedEmail(
                "membership/deactivation-notice",
                [address],
                "Tu cuenta de la AMS se desactivará por inactividad",
                new Dictionary<string, object?>
                {
                    ["first_name"] = info.FirstName,
                    ["deactivate_on"] = MailFormat.Date(deactivateOn),
                    ["login_url"] = app.Value.PublicBaseUrl.TrimEnd('/') + "/acceder",
                },
                accountId,
                "privacy",
                DeduplicationKey: $"deactivation-notice:{noticeId}"),
            ct);
    }

    internal async Task<(int Warned, int Erased)> HandleInactiveAsync(CancellationToken ct)
    {
        var settings = options.Value.Retention.InactiveAccounts;
        if (!settings.Enabled)
        {
            return (0, 0);
        }

        var now = time.GetUtcNow();
        var cutoff = RetentionRules.InactiveCutoff(now, settings.Years);
        var inactive = await identityPrivacy.FindInactiveAccountsAsync(cutoff, InactiveScanLimit, ct);
        if (inactive.Count == 0)
        {
            return (0, 0);
        }

        // Members and ex-members follow the ex-member rule, not this one.
        var withMembershipData = (await db.Periods.AsNoTracking().Where(p => inactive.Contains(p.AccountId)).Select(p => p.AccountId).Distinct().ToListAsync(ct))
            .Concat(await db.Payments.AsNoTracking().Where(p => inactive.Contains(p.AccountId)).Select(p => p.AccountId).Distinct().ToListAsync(ct))
            .Concat(await db.Subscriptions.AsNoTracking().Where(s => inactive.Contains(s.AccountId)).Select(s => s.AccountId).Distinct().ToListAsync(ct))
            .ToHashSet();
        var candidates = inactive.Where(id => !withMembershipData.Contains(id)).ToList();
        if (candidates.Count == 0)
        {
            return (0, 0);
        }

        var states = await identityPrivacy.GetPrivacyStatesAsync(candidates, ct);
        var notices = (await db.RetentionNotices
                .Where(n => n.Kind == RetentionKinds.InactiveAccount && candidates.Contains(n.AccountId))
                .ToListAsync(ct))
            .ToDictionary(n => n.AccountId);

        var toWarn = new List<Guid>();
        var toErase = new List<Guid>();
        foreach (var id in candidates)
        {
            if (!states.TryGetValue(id, out var state) || state.HasRoles)
            {
                continue;
            }

            var lastActivity = state.LastSignInAt ?? state.CreatedAt;
            if (notices.TryGetValue(id, out var notice) && RetentionRules.WarningStillValid(notice.NotifiedAt, lastActivity))
            {
                if (RetentionRules.GraceOver(notice.NotifiedAt, now, settings.GraceDays))
                {
                    toErase.Add(id);
                }
            }
            else
            {
                toWarn.Add(id);
            }
        }

        var cap = Math.Max(1, settings.MaxPerRun);
        toWarn = [.. toWarn.Take(cap)];
        toErase = [.. toErase.Take(cap)];
        if (settings.DryRun)
        {
            LogInactiveDryRun(toWarn.Count, toErase.Count);
            return (toWarn.Count, toErase.Count);
        }

        var warned = 0;
        foreach (var id in toWarn)
        {
            if (notices.TryGetValue(id, out var stale))
            {
                db.RetentionNotices.Remove(stale); // came back after the old warning: warn again
            }

            var notice = new RetentionNotice { Id = Guid.CreateVersion7(), AccountId = id, Kind = RetentionKinds.InactiveAccount, NotifiedAt = now };
            db.RetentionNotices.Add(notice);
            await db.SaveChangesAsync(ct);
            await SendWarningAsync(id, notice.Id, now.AddDays(Math.Max(1, settings.GraceDays)), settings.Years, ct);
            warned++;
        }

        var erased = 0;
        foreach (var id in toErase)
        {
            var report = await erasure.EraseAsync(id, ErasureSources.RetentionInactive, null, ct);
            if (report.Identity == IdentityErasureOutcome.Erased)
            {
                erased++;
            }
        }

        if (warned + erased > 0)
        {
            LogInactive(warned, erased);
        }

        return (warned, erased);
    }

    private async Task SendWarningAsync(Guid accountId, Guid noticeId, DateTimeOffset eraseOn, int years, CancellationToken ct)
    {
        var info = await identity.GetMailInfoAsync(accountId, ct);
        if (info is not { Email: { Length: > 0 } address })
        {
            return;
        }

        await email.EnqueueAsync(
            new TemplatedEmail(
                "membership/inactive-account-notice",
                [address],
                "Tu cuenta de la AMS se borrará por inactividad",
                new Dictionary<string, object?>
                {
                    ["first_name"] = info.FirstName,
                    ["years"] = years,
                    ["erase_on"] = MailFormat.Date(eraseOn),
                    ["login_url"] = app.Value.PublicBaseUrl.TrimEnd('/') + "/acceder",
                },
                accountId,
                "privacy",
                DeduplicationKey: $"inactive-notice:{noticeId}"),
            ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention: {Count} ex-member account(s) anonymised (last period ended more than {Years} years ago)")]
    private partial void LogExMembers(int count, int years);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention (dry run): {Count} ex-member account(s) would be anonymised")]
    private partial void LogExMembersDryRun(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention: {Warned} account(s) warned of deactivation, {Deactivated} deactivated")]
    private partial void LogDeactivation(int warned, int deactivated);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention (dry run): {Warned} account(s) would be warned of deactivation, {Deactivated} deactivated")]
    private partial void LogDeactivationDryRun(int warned, int deactivated);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention: {Warned} inactive account(s) warned, {Erased} erased")]
    private partial void LogInactive(int warned, int erased);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention (dry run): {Warned} inactive account(s) would be warned, {Erased} erased")]
    private partial void LogInactiveDryRun(int warned, int erased);
}
