using System.Globalization;
using System.Text;
using System.Text.Json;
using Ams.Audit.Contracts;
using Ams.Audit.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Audit.Alerts;

/// <summary>
/// Security alert digest and monthly access review. Works only from <c>audit.audit_log</c>: a cursor (last processed row id)
/// guarantees that a row is reported once; the quiet period batches bursts into one mail; a Postgres advisory lock makes
/// concurrent runs harmless. Logs counts only, never row contents.
/// </summary>
internal sealed partial class SecurityAlertService(
    AuditDbContext db,
    IEmailTransport transport,
    IOptions<SecurityAlertOptions> options,
    TimeProvider time,
    ILogger<SecurityAlertService> logger) : ISecurityAlertJobs
{
    private const string CursorKey = "cursor";
    private const string LastDigestKey = "last_digest";
    private const long AlertsLockId = 7_340_211;
    private const long MonthlyLockId = 7_340_212;

    public async Task<bool> RunAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var now = time.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await TryLockAsync(AlertsLockId, cancellationToken))
        {
            return false;
        }

        var cursor = await db.AlertStates.SingleOrDefaultAsync(s => s.Key == CursorKey, cancellationToken);
        if (cursor is null)
        {
            // First run: only the recent past counts, older history is never alerted.
            var since = now - settings.InitialLookback;
            var start = await db.AuditLog.Where(e => e.OccurredAt < since).MaxAsync(e => (long?)e.Id, cancellationToken) ?? 0;
            cursor = new AlertState { Key = CursorKey, LongValue = start };
            db.AlertStates.Add(cursor);
        }

        var from = cursor.LongValue ?? 0;
        var latest = await db.AuditLog.MaxAsync(e => (long?)e.Id, cancellationToken) ?? 0;
        if (latest <= from)
        {
            await CommitAsync(transaction, cancellationToken);
            return false;
        }

        var rows = await db.AuditLog.AsNoTracking()
            .Where(e => e.Id > from && e.Id <= latest && SecurityDigest.WatchedActions.Contains(e.Action))
            .OrderBy(e => e.Id)
            .Take(settings.MaxRowsPerRun)
            .ToListAsync(cancellationToken);
        var processedUpTo = rows.Count == settings.MaxRowsPerRun ? rows[^1].Id : latest;

        var digest = SecurityDigest.Build(rows.Select(ToAlertRow).ToList(), settings);
        if (digest is null)
        {
            // Nothing to report (for example fewer failed sign-ins than the spike threshold): the rows are consumed.
            cursor.LongValue = processedUpTo;
            await CommitAsync(transaction, cancellationToken);
            return false;
        }

        var lastDigest = await db.AlertStates.SingleOrDefaultAsync(s => s.Key == LastDigestKey, cancellationToken);
        if (lastDigest?.At is { } sentAt && now - sentAt < settings.QuietPeriod)
        {
            // Quiet period: keep the rows pending; they are part of the next digest.
            LogQuiet(rows.Count);
            await CommitAsync(transaction, cancellationToken);
            return false;
        }

        var to = settings.AlertEmail?.Trim();
        if (string.IsNullOrEmpty(to))
        {
            LogNotConfigured(rows.Count);
        }
        else
        {
            try
            {
                await transport.SendAsync(new EmailMessage([to], "[AMS] " + digest.Value.Subject, digest.Value.Body), cancellationToken);
            }
#pragma warning disable CA1031 // A failed mail must keep the rows pending (retried on the next run), not break the job.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSendFailed(ex, rows.Count);
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        cursor.LongValue = processedUpTo;
        if (lastDigest is null)
        {
            db.AlertStates.Add(new AlertState { Key = LastDigestKey, At = now });
        }
        else
        {
            lastDigest.At = now;
        }

        await CommitAsync(transaction, cancellationToken);
        LogSent(rows.Count);
        return !string.IsNullOrEmpty(to);
    }

    public async Task<bool> SendMonthlyReviewAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        var localNow = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone);
        var firstOfThisMonth = new DateTime(localNow.Year, localNow.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var firstOfPrevious = firstOfThisMonth.AddMonths(-1);
        var periodStart = new DateTimeOffset(firstOfPrevious, zone.GetUtcOffset(firstOfPrevious)).ToUniversalTime();
        var periodEnd = new DateTimeOffset(firstOfThisMonth, zone.GetUtcOffset(firstOfThisMonth)).ToUniversalTime();
        var key = "monthly:" + firstOfPrevious.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        var to = settings.AlertEmail?.Trim();
        if (string.IsNullOrEmpty(to))
        {
            LogReviewNotConfigured();
            return false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await TryLockAsync(MonthlyLockId, cancellationToken) || await db.AlertStates.AnyAsync(s => s.Key == key, cancellationToken))
        {
            return false;
        }

        var rows = await db.AuditLog.AsNoTracking()
            .Where(e => e.OccurredAt >= periodStart && e.OccurredAt < periodEnd && e.ActorEmail != null)
            .Select(e => new { e.ActorEmail, e.Action, e.Data })
            .ToListAsync(cancellationToken);
        var perAdmin = rows
            .GroupBy(r => r.ActorEmail!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AdminCounts(
                g.Key,
                g.Count(),
                g.Count(r => r.Action == SecurityAuditActions.SensitiveView),
                g.Count(r => r.Action == SecurityAuditActions.MembersExported && IncludesSensitive(r.Data)),
                g.Count(r => r.Action == SecurityAuditActions.RolesChanged)))
            .OrderByDescending(c => c.SensitiveViews + c.SensitiveExports).ThenBy(c => c.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var body = BuildReview(firstOfPrevious, perAdmin);
        try
        {
            await transport.SendAsync(
                new EmailMessage([to], $"[AMS] Revisión mensual de accesos a datos sensibles ({firstOfPrevious:yyyy-MM})", body),
                cancellationToken);
        }
#pragma warning disable CA1031 // Retried by the next run (the month is not marked as sent).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReviewFailed(ex);
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        db.AlertStates.Add(new AlertState { Key = key, At = time.GetUtcNow() });
        await CommitAsync(transaction, cancellationToken);
        LogReviewSent(perAdmin.Count);
        return true;
    }

    internal static string BuildReview(DateTime month, IReadOnlyList<AdminCounts> perAdmin)
    {
        ArgumentNullException.ThrowIfNull(perAdmin);

        var builder = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"Revisión mensual de acciones de administración: {month:yyyy-MM}.")
            .AppendLine()
            .AppendLine("Cuántas veces ha actuado cada administrador. Comprobad que cada consulta o exportación sensible tiene una razón conocida")
            .AppendLine("(el motivo queda en el historial de auditoría del panel) y que nadie tiene más acceso del que necesita.")
            .AppendLine();
        if (perAdmin.Count == 0)
        {
            builder.AppendLine("Sin actividad de administración registrada este mes.");
        }

        foreach (var admin in perAdmin)
        {
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"- {admin.Email}: {admin.SensitiveViews} consulta(s) sensible(s), {admin.SensitiveExports} exportación(es) con columnas sensibles, {admin.RoleChanges} cambio(s) de roles, {admin.TotalActions} acción(es) en total.");
        }

        return builder.ToString();
    }

    internal sealed record AdminCounts(string Email, int TotalActions, int SensitiveViews, int SensitiveExports, int RoleChanges);

    private static bool IncludesSensitive(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return false;
        }

        using var document = JsonDocument.Parse(data);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("includeSensitive", out var value)
            && value.ValueKind == JsonValueKind.True;
    }

    private static AlertRow ToAlertRow(AuditEntry e)
    {
        JsonElement? data = null;
        if (e.Data is { Length: > 0 })
        {
            using var document = JsonDocument.Parse(e.Data);
            data = document.RootElement.Clone();
        }

        return new AlertRow(e.Id, e.OccurredAt, e.Action, e.Entity, e.EntityId, e.ActorEmail, data);
    }

    private async Task<bool> TryLockAsync(long lockId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({lockId}) AS \"Value\"").SingleAsync(cancellationToken);

    private async Task CommitAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Security digest sent ({Count} audit rows)")]
    private partial void LogSent(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Security digest held back by the quiet period ({Count} audit rows pending)")]
    private partial void LogQuiet(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Security digest not mailed: Security:AlertEmail (or Membership:BoardEmail) is not configured ({Count} audit rows)")]
    private partial void LogNotConfigured(int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not send the security digest ({Count} audit rows stay pending)")]
    private partial void LogSendFailed(Exception ex, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Monthly access review not mailed: Security:AlertEmail (or Membership:BoardEmail) is not configured")]
    private partial void LogReviewNotConfigured();

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not send the monthly access review")]
    private partial void LogReviewFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monthly access review sent ({Admins} admins)")]
    private partial void LogReviewSent(int admins);
}
