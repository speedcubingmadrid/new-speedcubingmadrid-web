using System.Text.Json;
using Ams.SharedKernel.Auditing;

namespace Ams.Audit.Infrastructure;

/// <summary>An encrypted snapshot kept for legal reasons after an erasure (<c>audit.legal_records</c>).</summary>
internal sealed class LegalRecord
{
    public Guid Id { get; set; }

    public string Entity { get; set; } = string.Empty;

    public string EntityId { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    /// <summary>JSON snapshot, encrypted at rest (Data Protection, purpose <c>Ams.Audit.legal_records.payload</c>).</summary>
    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The retention job deletes the row after this instant.</summary>
    public DateTimeOffset KeepUntil { get; set; }
}

/// <summary>EF implementation of <see cref="ILegalRecordStore"/>.</summary>
internal sealed class LegalRecordStore(AuditDbContext db, TimeProvider time) : ILegalRecordStore
{
    public async Task<Guid> StoreAsync(string entity, string entityId, string kind, object record, DateTimeOffset keepUntil, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(record);

        var row = new LegalRecord
        {
            Id = Guid.CreateVersion7(),
            Entity = entity,
            EntityId = entityId,
            Kind = kind,
            Payload = JsonSerializer.Serialize(record),
            CreatedAt = time.GetUtcNow(),
            KeepUntil = keepUntil,
        };
        db.LegalRecords.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return row.Id;
    }
}
