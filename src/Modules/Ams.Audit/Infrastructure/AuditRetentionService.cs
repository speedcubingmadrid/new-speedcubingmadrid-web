using Ams.Audit.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Audit.Infrastructure;

/// <summary>
/// <see cref="IAuditRetentionJob"/>. The audit log stays append-only for everybody else: the database trigger only lets a
/// row go when the transaction set <c>ams.audit_purge = on</c> and the row is older than the retention period.
/// </summary>
internal sealed partial class AuditRetentionService(AuditDbContext db, TimeProvider time, ILogger<AuditRetentionService> logger) : IAuditRetentionJob
{
    public async Task<(int LegalRecords, int AuditRows)> PurgeAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var legal = await db.LegalRecords.Where(r => r.KeepUntil < now).ExecuteDeleteAsync(cancellationToken);

        var cutoff = now.AddYears(-AuditRetentionJobs.Years);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL ams.audit_purge = 'on'", cancellationToken);
        var rows = await db.AuditLog.Where(e => e.OccurredAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (legal > 0 || rows > 0)
        {
            LogPurged(legal, rows);
        }

        return (legal, rows);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Audit retention: {LegalRecords} legal record(s) and {AuditRows} audit row(s) deleted")]
    private partial void LogPurged(int legalRecords, int auditRows);
}
