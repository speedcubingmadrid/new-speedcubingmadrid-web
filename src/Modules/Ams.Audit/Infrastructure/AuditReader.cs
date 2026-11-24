using System.Text.Json;
using Ams.Audit.Contracts;
using Ams.SharedKernel.Paging;
using Microsoft.EntityFrameworkCore;

namespace Ams.Audit.Infrastructure;

/// <summary>Read side of the audit log (<see cref="IAuditApi"/>).</summary>
internal sealed class AuditReader(AuditDbContext db) : IAuditApi
{
    public async Task<IReadOnlyList<AuditEntryDto>> GetLatestAsync(int count, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(count, 1, 500);
        var rows = await db.AuditLog.AsNoTracking()
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
        return rows.Select(e => ToDto(e, includeData: false)).ToList();
    }

    public async Task<PagedResult<AuditEntryDto>> GetForEntityAsync(string entityId, PagedQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        ArgumentNullException.ThrowIfNull(query);
        var source = db.AuditLog.AsNoTracking().Where(e => e.EntityId == entityId);
        var total = await source.CountAsync(cancellationToken);
        var rows = await source
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Skip(query.Skip).Take(query.SafePageSize)
            .ToListAsync(cancellationToken);
        return PagedResult.Create<AuditEntryDto>(rows.Select(e => ToDto(e, includeData: true)).ToList(), query, total);
    }

    private static AuditEntryDto ToDto(AuditEntry e, bool includeData)
    {
        JsonElement? data = null;
        if (includeData && e.Data is { Length: > 0 })
        {
            using var document = JsonDocument.Parse(e.Data);
            data = document.RootElement.Clone();
        }

        return new AuditEntryDto(e.Id, e.OccurredAt, e.Action, e.Entity, e.EntityId, e.ActorEmail, data);
    }
}
