using System.Text.Json;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;

namespace Ams.Audit.Infrastructure;

/// <summary>A legal record without its content (the list of the panel).</summary>
internal sealed record LegalRecordItem(Guid Id, string Entity, string EntityId, string Kind, DateTimeOffset CreatedAt, DateTimeOffset KeepUntil);

/// <summary>A legal record with its decrypted content.</summary>
internal sealed record LegalRecordDetail(Guid Id, string Entity, string EntityId, string Kind, DateTimeOffset CreatedAt, DateTimeOffset KeepUntil, JsonElement Record);

internal sealed record LegalRecordRevealBody(string? Reason);

/// <summary>The file handed to an auditor: who generated it, when, why, and every record still kept, decrypted.</summary>
internal sealed record LegalRecordExport(DateTimeOffset GeneratedAt, string? GeneratedBy, string Reason, IReadOnlyList<LegalRecordDetail> Records);

/// <summary>
/// B12: the board reads the encrypted legal records (one, with a reason) and exports them all for an auditor (with a
/// reason). Every decryption is audited; the list shows no content.
/// </summary>
internal sealed class LegalRecordService(AuditDbContext db, IAuditLog audit, ISensitiveAccessLog sensitive, TimeProvider time)
{
    public const string ExportedAction = "legal_records.exported";

    public const int ReasonMinLength = 3;

    public const int ReasonMaxLength = 200;

    public static string? CleanReason(string? reason)
    {
        var clean = reason?.Trim();
        return clean is { Length: >= ReasonMinLength and <= ReasonMaxLength } ? clean : null;
    }

    public async Task<IReadOnlyList<LegalRecordItem>> ListAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await db.LegalRecords.AsNoTracking()
            .Where(r => r.KeepUntil > now)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new LegalRecordItem(r.Id, r.Entity, r.EntityId, r.Kind, r.CreatedAt, r.KeepUntil))
            .ToListAsync(ct);
    }

    /// <summary>Null when the record does not exist or has expired.</summary>
    public async Task<LegalRecordDetail?> RevealAsync(Guid id, string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var row = await db.LegalRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.KeepUntil > now, ct);
        if (row is null)
        {
            return null;
        }

        await sensitive.ViewedAsync("legal_record", row.Id.ToString(), reason, ct);
        return ToDetail(row);
    }

    public async Task<LegalRecordExport> ExportAsync(string reason, string? generatedBy, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var rows = await db.LegalRecords.AsNoTracking().Where(r => r.KeepUntil > now).OrderBy(r => r.CreatedAt).ToListAsync(ct);
        await audit.RecordAsync(ExportedAction, "legal_record", null, new { reason, count = rows.Count }, ct);
        return new LegalRecordExport(now, generatedBy, reason, [.. rows.Select(ToDetail)]);
    }

    private static LegalRecordDetail ToDetail(LegalRecord row)
    {
        using var document = JsonDocument.Parse(row.Payload);
        return new LegalRecordDetail(row.Id, row.Entity, row.EntityId, row.Kind, row.CreatedAt, row.KeepUntil, document.RootElement.Clone());
    }
}
