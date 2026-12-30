using Ams.Membership.Contracts;

namespace Ams.Membership.Billing;

/// <summary>Entry point Hangfire resolves for <see cref="IMembershipJobs"/>: delegates to the expiry, reminders and members-group services.</summary>
internal sealed class MembershipJobsRunner(MembershipExpiryService expiry, MembershipReminderService reminders, MembersGroupSync groupSync) : IMembershipJobs
{
    public Task<int> ExpirePeriodsAsync(CancellationToken cancellationToken = default) => expiry.ExpirePeriodsAsync(cancellationToken);

    public Task<int> SendRemindersAsync(CancellationToken cancellationToken = default) => reminders.RunAsync(cancellationToken);

    public Task<int> SyncMembersGroupAsync(CancellationToken cancellationToken = default) => groupSync.RunAsync(cancellationToken);
}
