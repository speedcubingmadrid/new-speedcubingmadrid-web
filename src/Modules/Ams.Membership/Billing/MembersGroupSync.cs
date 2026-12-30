using Ams.Google;
using Ams.Identity.Contracts;
using Ams.Membership.Admin;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.SharedKernel.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Billing;

/// <summary>
/// Members' Google Group sync (phase 1, job <c>members-group-sync</c>): the group <see cref="GoogleOptions.MembersGroupFor"/> of the server's mode
/// holds the addresses that get the membership e-mails of every current member (the member; for minors their guardians, plus
/// the minor from 14 with own access). Runs hourly and does nothing unless <see cref="GoogleOptions.SyncGroups"/> is on.
/// See <see cref="GroupSyncPlanner"/> for what is added, removed and never touched.
/// </summary>
internal sealed partial class MembersGroupSync(
    MembershipDbContext db,
    MemberDirectory directory,
    IIdentityApi identity,
    IGoogleGroupMembers google,
    IOptions<GoogleOptions> options,
    IOptions<AppOptions> app,
    TimeProvider time,
    ILogger<MembersGroupSync> logger)
{
    /// <summary>Runs one reconciliation; returns how many addresses were added or removed (0 when the sync is off).</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.SyncGroups)
        {
            return 0;
        }

        var group = settings.MembersGroupFor(app.Value.Mode);
        if (string.IsNullOrEmpty(group))
        {
            LogNoGroup();
            return 0;
        }

        // The real group is in use: a staging or local server must never change it, whatever its settings say.
        if (app.Value.Mode != AppMode.Production && string.Equals(group, GoogleOptions.ProductionMembersGroup, StringComparison.OrdinalIgnoreCase))
        {
            LogProductionGroupRefused(group);
            return 0;
        }

        var run = new GroupSyncRun { Id = Guid.CreateVersion7(), GroupEmail = group, RunAt = time.GetUtcNow() };
        try
        {
            var wanted = await WantedAsync(ct);
            var inGroup = await google.ListAsync(group, ct);
            var managed = await db.GroupSyncAddresses.Where(a => a.GroupEmail == group).ToListAsync(ct);
            var plan = GroupSyncPlanner.Plan(wanted, inGroup, managed.Select(a => a.Email));
            if (plan.RemovalsHeld)
            {
                run.Error = "removals_held";
                LogRemovalsHeld(group);
            }

            var now = time.GetUtcNow();
            foreach (var address in plan.Add)
            {
                try
                {
                    await google.AddAsync(group, address, ct);
                    db.GroupSyncAddresses.Add(new GroupSyncAddress { GroupEmail = group, Email = address, AddedAt = now });
                    run.Added++;
                }
                catch (GoogleApiException e)
                {
                    // One refused address (an outside domain the group does not accept, say) must not stop the others.
                    run.Failed++;
                    LogAddressFailed(e, group);
                }
            }

            foreach (var address in plan.Adopt)
            {
                db.GroupSyncAddresses.Add(new GroupSyncAddress { GroupEmail = group, Email = address, AddedAt = now });
            }

            foreach (var address in plan.Remove)
            {
                try
                {
                    await google.RemoveAsync(group, address, ct);
                    db.GroupSyncAddresses.Remove(managed.First(a => a.Email == address));
                    run.Removed++;
                }
                catch (GoogleApiException e)
                {
                    run.Failed++;
                    LogAddressFailed(e, group);
                }
            }

            foreach (var address in plan.Forget)
            {
                db.GroupSyncAddresses.Remove(managed.First(a => a.Email == address));
            }

            if (run.Failed > 0 && run.Error is null)
            {
                run.Error = "some_addresses_failed";
            }
        }
        catch (GoogleApiException e)
        {
            run.Error = "google_unavailable";
            LogRunFailed(e, group);
        }

        db.GroupSyncRuns.Add(run);
        await db.SaveChangesAsync(ct);
        LogRun(group, run.Added, run.Removed, run.Failed);
        return run.Added + run.Removed;
    }

    /// <summary>The addresses of every current member, by the membership e-mail recipient rule.</summary>
    private async Task<HashSet<string>> WantedAsync(CancellationToken ct)
    {
        var rows = await directory.LoadRowsAsync(ct);
        var members = rows.Where(r => r.State.IsMember()).Select(r => r.AccountId).ToList();
        var declared = await db.Members.AsNoTracking()
            .Where(m => members.Contains(m.AccountId) && m.GuardianEmail != null)
            .ToDictionaryAsync(m => m.AccountId, m => m.GuardianEmail, ct);

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var accountId in members)
        {
            var info = await identity.GetMailInfoAsync(accountId, ct);
            if (info is null)
            {
                continue;
            }

            var age = await identity.GetAgeAsync(accountId, ct);
            var recipients = age is null ? NotificationRecipients.Member : NotificationRecipientsRule.For(age, info.HasOwnAccess);
            foreach (var address in NotificationRecipientsRule.Addresses(recipients, info, declared.GetValueOrDefault(accountId)))
            {
                wanted.Add(address.ToLowerInvariant());
            }
        }

        return wanted;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Members group sync is on but the members' group is empty: nothing done")]
    private partial void LogNoGroup();

    [LoggerMessage(Level = LogLevel.Error, Message = "Members group sync refused: {Group} is the production group and App:Mode is not Production")]
    private partial void LogProductionGroupRefused(string group);

    [LoggerMessage(Level = LogLevel.Information, Message = "Members group sync of {Group}: {Added} added, {Removed} removed, {Failed} failed")]
    private partial void LogRun(string group, int added, int removed, int failed);

    [LoggerMessage(Level = LogLevel.Error, Message = "Members group sync of {Group}: too many removals at once, all removals held for a person to check")]
    private partial void LogRemovalsHeld(string group);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Members group sync of {Group}: one address could not be changed")]
    private partial void LogAddressFailed(Exception e, string group);

    [LoggerMessage(Level = LogLevel.Error, Message = "Members group sync of {Group}: Google unavailable, nothing changed")]
    private partial void LogRunFailed(Exception e, string group);
}
