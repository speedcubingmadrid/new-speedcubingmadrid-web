namespace Ams.Messaging.Contracts;

/// <summary>Background job identifiers of the module; the host registers them with Hangfire.</summary>
public static class MessagingJobs
{
    public const string SweeperJobId = "email-sweeper";

    /// <summary>Every 10 minutes.</summary>
    public const string SweeperCron = "*/10 * * * *";

    public const string BounceReaderJobId = "email-bounces";

    /// <summary>Every hour at minute 17.</summary>
    public const string BounceReaderCron = "17 * * * *";
}

/// <summary>Hourly bounce reader (Gmail transport only; does nothing with the File or SMTP transports).</summary>
public interface IEmailBounceJob
{
    /// <returns>How many failed recipients were recorded in this run.</returns>
    Task<int> ReadBouncesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Entry points of the recurring jobs of Messaging (resolved by Hangfire from the DI container).</summary>
public interface IMessagingJobs
{
    /// <summary>
    /// Re-dispatches e-mails that are still <c>queued</c> long after they were queued (their Hangfire job was lost, e.g. the
    /// storage was down at insert time). Safe to run any number of times and concurrently with the normal jobs: the send job
    /// takes a per-row lock and ignores rows that are no longer queued, so a mail is never sent twice.
    /// </summary>
    /// <returns>How many e-mails were handed over again.</returns>
    Task<int> SweepQueuedAsync(CancellationToken cancellationToken = default);
}
