using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Status;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;

namespace Ams.Membership.Admin;

/// <summary>Membership part of the admin file of one account, and the logged reveal of its sensitive data.</summary>
internal sealed class MemberFileService(MembershipDbContext db, MembershipStateReader reader, ISensitiveAccessLog sensitiveLog, TimeProvider time)
{
    public static readonly string[] RevealableFields = ["nif", "phone", "guardian"];

    public const int ReasonMin = 3;
    public const int ReasonMax = 200;

    /// <summary>Optimistic-concurrency token of the member row (members has no xmin column): the <c>updated_at</c> ticks, "0" while there is no row.</summary>
    internal static string VersionOf(Member? member) => member is null ? "0" : member.UpdatedAt.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public async Task<MemberFileResponse> GetAsync(Guid accountId, CancellationToken ct)
    {
        var snapshot = await reader.ReadAsync(accountId, ct);
        var member = snapshot.Member;
        var periods = snapshot.Periods.OrderByDescending(p => p.StartsAt).ToList();

        var payments = (await db.Payments.AsNoTracking()
                .Where(p => p.AccountId == accountId)
                .OrderByDescending(p => p.PaidAt)
                .ToListAsync(ct))
            .Select(p => new PaymentItem(p.Id, p.PaidAt, p.Kind, p.AmountGross, p.StripeFee, p.AmountNet, p.Status, p.RefundedAmount, p.Source, p.Method, p.ReceiptUrl))
            .ToList();

        var consentRows = await db.Consents.AsNoTracking()
            .Where(c => c.AccountId == accountId)
            .OrderByDescending(c => c.GivenAt)
            .ToListAsync(ct);
        var history = consentRows.Select(ToItem).ToList();
        var current = ConsentTypes.All
            .Select(t => consentRows.FirstOrDefault(c => c.Type == t))
            .Where(c => c is not null)
            .Select(c => ToItem(c!))
            .ToList();

        var sub = snapshot.Subscription;
        var now = time.GetUtcNow();
        var scheduled = periods.Any(p => p.ClosedAt is null && p.EndReason is not null && p.EndsAt > now);
        var first = periods.Count == 0 ? (DateOnly?)null : MadridTime.DateOf(periods.Min(p => p.StartsAt));

        return new MemberFileResponse(
            accountId,
            StatusEndpoints.StateName(snapshot.State),
            member?.HistoricalSince ?? first,
            member?.HistoricalSinceReason,
            first,
            member?.Level,
            periods.Count == 0 ? member?.Source : MemberDirectory.OriginOf(sub is not null, periods.Select(p => p.Cause)),
            scheduled,
            [.. periods.Select(p => new PeriodItem(p.Id, p.StartsAt, p.EndsAt, p.Cause, p.ClosedAt, p.EndCause, p.EndReason))],
            payments,
            new ConsentsSection(current, history),
            member?.Nif is not null,
            member?.Phone is not null,
            member?.HasGuardianData == true,
            sub is null ? null : new SubscriptionItem(sub.Status, sub.CancelAtPeriodEnd, sub.CurrentPeriodEnd),
            VersionOf(member));
    }

    /// <summary>Returns the requested sensitive values and writes the sensitive-access log with the reason (never the values).</summary>
    public async Task<AdminResult<RevealResponse>> RevealAsync(Guid accountId, RevealBody body, CancellationToken ct)
    {
        var reason = body.Reason?.Trim();
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
        {
            return AdminResult<RevealResponse>.Fail(400, "reason_required", "Indica el motivo (entre 3 y 200 caracteres).");
        }

        var fields = body.Fields?.Select(f => f?.Trim().ToLowerInvariant() ?? string.Empty).Distinct().ToArray() ?? [];
        if (fields.Length == 0 || fields.Any(f => !RevealableFields.Contains(f)))
        {
            return AdminResult<RevealResponse>.Fail(400, "invalid_fields", "Campos no válidos.");
        }

        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.AccountId == accountId, ct);
        if (member is null)
        {
            return AdminResult<RevealResponse>.Fail(404, "not_found", "No encontrado.");
        }

        await sensitiveLog.ViewedAsync("member", accountId.ToString(), $"{reason} [{string.Join(',', fields)}]", ct);
        return AdminResult<RevealResponse>.Ok(new RevealResponse(
            fields.Contains("nif") ? member.Nif : null,
            fields.Contains("phone") ? member.Phone : null,
            fields.Contains("guardian") && member.HasGuardianData
                ? new GuardianReveal(member.GuardianName, member.GuardianNif, member.GuardianEmail, member.GuardianPhone)
                : null));
    }

    private static ConsentItem ToItem(Consent c) => new(c.Type, c.Granted, c.TextVersion, c.GivenByGuardian, c.GivenAt);
}
