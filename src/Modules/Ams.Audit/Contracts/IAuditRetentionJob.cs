namespace Ams.Audit.Contracts;

/// <summary>Background job identifiers of the audit retention; the host registers them with Hangfire.</summary>
public static class AuditRetentionJobs
{
    public const string JobId = "audit-retention";

    /// <summary>Every day at 03:30 (Europe/Madrid), before the 04:00 backup.</summary>
    public const string Cron = "30 3 * * *";

    /// <summary>Anything kept for a legal reason is kept at most this long (board decision 2026-12-12).</summary>
    public const int Years = 6;
}

/// <summary>Daily purge: expired legal records, and audit rows older than <see cref="AuditRetentionJobs.Years"/> years.</summary>
public interface IAuditRetentionJob
{
    /// <returns>Legal records and audit rows deleted.</returns>
    Task<(int LegalRecords, int AuditRows)> PurgeAsync(CancellationToken cancellationToken = default);
}
