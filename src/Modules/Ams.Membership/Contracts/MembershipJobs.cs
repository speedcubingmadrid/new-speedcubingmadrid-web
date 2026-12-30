namespace Ams.Membership.Contracts;

/// <summary>Background job identifiers of the module; the host registers them with Hangfire.</summary>
public static class MembershipJobs
{
    public const string ExpireJobId = "membership-expire";

    /// <summary>Every day at 01:00 (evaluated in the Europe/Madrid time zone by the host).</summary>
    public const string ExpireCron = "0 1 * * *";

    public const string RemindersJobId = "membership-reminders";

    /// <summary>Every day at 04:30 (Europe/Madrid): renewal notices, abandoned checkouts, 18th-birthday notice, board summary.</summary>
    public const string RemindersCron = "30 4 * * *";

    public const string MembersGroupJobId = "members-group-sync";

    /// <summary>Every hour at :20 (Europe/Madrid). Does nothing unless <c>Google:SyncGroups</c> is on.</summary>
    public const string MembersGroupCron = "20 * * * *";
}

/// <summary>Entry points of the recurring jobs of Membership (resolved by Hangfire from the DI container).</summary>
public interface IMembershipJobs
{
    /// <summary>
    /// Closes the periods that ended with no contiguous successor (<c>expired</c>, or <c>cancelled</c> when the subscription
    /// was cancelled), publishes <see cref="MembershipEnded"/> and queues the "membership ended" e-mail for each. Safe to run any number of times.
    /// </summary>
    /// <returns>How many memberships ended in this run.</returns>
    Task<int> ExpirePeriodsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The daily <c>reminders</c> job: 30-day renewal notices, abandoned-checkout reminders (24 h and 7 d), the notice for
    /// members who turned 18 while the payments are still in the guardian's name, and the board's daily summary. Every mail
    /// has a deduplication key and the sent markers are stored, so running it any number of times never double-sends.
    /// </summary>
    /// <returns>How many e-mails were queued in this run.</returns>
    Task<int> SendRemindersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reconciles the members' Google Group with the current members (adds the missing addresses, removes the ones the web
    /// added that are no longer wanted, never touches addresses added by hand) and logs a <c>group_sync_runs</c> row.
    /// </summary>
    /// <returns>How many addresses were added or removed (0 when <c>Google:SyncGroups</c> is off).</returns>
    Task<int> SyncMembersGroupAsync(CancellationToken cancellationToken = default);
}
