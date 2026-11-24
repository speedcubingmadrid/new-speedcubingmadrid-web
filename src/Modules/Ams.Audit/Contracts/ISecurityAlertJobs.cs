namespace Ams.Audit.Contracts;

/// <summary>Background job identifiers of the security alerts; the host registers them with Hangfire.</summary>
public static class SecurityAlertJobs
{
    public const string AlertsJobId = "security-alerts";

    /// <summary>Every 10 minutes.</summary>
    public const string AlertsCron = "*/10 * * * *";

    public const string MonthlyReviewJobId = "security-monthly-review";

    /// <summary>The 1st of every month at 08:00 (evaluated in the Europe/Madrid time zone by the host).</summary>
    public const string MonthlyReviewCron = "0 8 1 * *";
}

/// <summary>Entry points of the recurring security jobs (resolved by Hangfire from the DI container).</summary>
public interface ISecurityAlertJobs
{
    /// <summary>
    /// Reads the audit rows written since the last run and mails one digest to the board when something needs attention
    /// (failed-login spike, lockouts, admin sign-ins, role changes, sensitive views/exports, rejected webhooks).
    /// Every row is reported at most once; digests are at least the quiet period apart. Safe to run concurrently.
    /// </summary>
    /// <returns><c>true</c> when a digest was mailed.</returns>
    Task<bool> RunAsync(CancellationToken cancellationToken = default);

    /// <summary>Mails the sensitive-access review of the previous calendar month (counts per admin), once per month.</summary>
    /// <returns><c>true</c> when the review was mailed.</returns>
    Task<bool> SendMonthlyReviewAsync(CancellationToken cancellationToken = default);
}
