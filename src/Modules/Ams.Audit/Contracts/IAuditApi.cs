using System.Text.Json;
using Ams.SharedKernel.Paging;

namespace Ams.Audit.Contracts;

/// <summary>
/// One row of the audit log as shown in the admin panel. <paramref name="Data"/> is the row's jsonb (field names, reasons,
/// counts; never sensitive values by the audit rules) and is null where a listing deliberately leaves it out.
/// The client IP and user agent are never exposed.
/// </summary>
public sealed record AuditEntryDto(
    long Id,
    DateTimeOffset OccurredAt,
    string Action,
    string Entity,
    string? EntityId,
    string? ActorEmail,
    JsonElement? Data);

/// <summary>Public surface of the Audit module. Writing goes through <c>IAuditLog</c> (SharedKernel); this is the read side for the admin panel.</summary>
public interface IAuditApi
{
    /// <summary>The newest <paramref name="count"/> entries (1..500), newest first, without <see cref="AuditEntryDto.Data"/>.</summary>
    Task<IReadOnlyList<AuditEntryDto>> GetLatestAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>Entries whose entity id is <paramref name="entityId"/> (any entity type: audit rows and sensitive-access rows), newest first, with data.</summary>
    Task<PagedResult<AuditEntryDto>> GetForEntityAsync(string entityId, PagedQuery query, CancellationToken cancellationToken = default);
}
