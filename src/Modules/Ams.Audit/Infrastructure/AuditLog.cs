using System.Text.Json;
using Ams.SharedKernel.Auditing;

namespace Ams.Audit.Infrastructure;

/// <summary>EF implementation of <see cref="IAuditLog"/> (D-007). Fills actor, acting-as, IP and user agent from <see cref="ICurrentUser"/>.</summary>
internal sealed class AuditLog(AuditDbContext db, ICurrentUser currentUser, TimeProvider time) : IAuditLog
{
    public async Task RecordAsync(string action, string entity, string? entityId, object? data = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);

        db.AuditLog.Add(new AuditEntry
        {
            OccurredAt = time.GetUtcNow(),
            Action = action,
            Entity = entity,
            EntityId = entityId,
            ActorId = currentUser.AccountId,
            ActorEmail = Truncate(currentUser.ActorEmail, 254),
            ActingAsId = currentUser.ActingAsId,
            IpAddress = currentUser.IpAddress,
            UserAgent = Truncate(currentUser.UserAgent, 400),
            Data = data is null ? null : JsonSerializer.Serialize(data),
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string? Truncate(string? value, int max) =>
        value is { Length: > 0 } && value.Length > max ? value[..max] : value;
}

internal sealed class SensitiveAccessLog(IAuditLog audit) : ISensitiveAccessLog
{
    public const string Action = "sensitive.view";

    public Task ViewedAsync(string entity, string entityId, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return audit.RecordAsync(Action, entity, entityId, new { reason }, cancellationToken);
    }
}
