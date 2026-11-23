namespace Ams.Messaging.Contracts;

/// <summary>Identifiers of the e-mail log retention job; the host registers it with Hangfire.</summary>
public static class MailRetentionJobs
{
    public const string JobId = "email-log-retention";

    /// <summary>Every day at 03:30 (Europe/Madrid).</summary>
    public const string Cron = "30 3 * * *";
}

/// <summary>
/// Retention of the e-mail log (D-055, "logs 90 days", to confirm with the board): once a row is older than
/// <c>Privacy:Retention:EmailLog:Days</c> its addresses, subject and model are blanked; the row (template, status, dates) stays
/// because it also carries deduplication keys. Disabled by default (<c>Privacy:Retention:EmailLog:Enabled</c>).
/// </summary>
public interface IEmailRetentionJob
{
    /// <returns>How many rows were blanked (or would be, in dry-run). 0 when the job is disabled.</returns>
    Task<int> ScrubOldAsync(CancellationToken cancellationToken = default);
}
