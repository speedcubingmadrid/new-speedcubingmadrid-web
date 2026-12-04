using Ams.Membership.Contracts;

namespace Ams.Membership.Billing;

/// <summary>Entry point Hangfire resolves for <see cref="IMembershipJobs"/>: delegates to the expiry and reminders services.</summary>
internal sealed class MembershipJobsRunner(MembershipExpiryService expiry, MembershipReminderService reminders) : IMembershipJobs
{
    public Task<int> ExpirePeriodsAsync(CancellationToken cancellationToken = default) => expiry.ExpirePeriodsAsync(cancellationToken);

    public Task<int> SendRemindersAsync(CancellationToken cancellationToken = default) => reminders.RunAsync(cancellationToken);
}
