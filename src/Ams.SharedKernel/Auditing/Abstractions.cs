namespace Ams.SharedKernel.Auditing;

/// <summary>Who is acting. Implemented by the API host (HTTP) and by a system fallback for background work.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    /// <summary>The real authenticated account, or null for anonymous/system.</summary>
    Guid? AccountId { get; }

    /// <summary>The account being acted on behalf of (guardian acting as a minor, board member acting as a user), if any.</summary>
    Guid? ActingAsId { get; }

    IReadOnlyCollection<string> Roles { get; }

    string? IpAddress { get; }

    string? UserAgent { get; }

    /// <summary>E-mail of the signed-in admin (board panel), or null. Recorded in audit rows next to the account link.</summary>
    string? ActorEmail => null;
}

/// <summary>Append-only audit trail (D-007). Never put sensitive values (NIF, birth date, tokens) in <c>data</c>.</summary>
public interface IAuditLog
{
    /// <param name="action">Stable dotted name, e.g. <c>member.updated</c>.</param>
    /// <param name="entity">Entity kind, e.g. <c>member</c>.</param>
    /// <param name="entityId">Identifier of the entity, if any.</param>
    /// <param name="data">Small JSON-serializable object with non-sensitive context.</param>
    Task RecordAsync(string action, string entity, string? entityId, object? data = null, CancellationToken cancellationToken = default);
}

/// <summary>Records that someone looked at sensitive data (writes <c>action = 'sensitive.view'</c> to the audit log).</summary>
public interface ISensitiveAccessLog
{
    Task ViewedAsync(string entity, string entityId, string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// What the law requires to keep about a person after their account is erased (payments with the payer identity, consent
/// proofs, membership book): stored by the Audit module <b>encrypted</b>, readable only by a later board lookup or for an
/// auditor, and deleted when <c>keepUntil</c> passes (at most 6 years after the last fact, board decision 2026-12-12).
/// </summary>
public interface ILegalRecordStore
{
    /// <param name="entity">Entity kind, e.g. <c>account</c>.</param>
    /// <param name="entityId">Identifier of the entity.</param>
    /// <param name="kind">What the record holds, e.g. <c>erased_account</c>.</param>
    /// <param name="record">JSON-serializable snapshot (sensitive values allowed: it is encrypted).</param>
    /// <param name="keepUntil">When the record must be deleted.</param>
    /// <returns>The id of the stored record.</returns>
    Task<Guid> StoreAsync(string entity, string entityId, string kind, object record, DateTimeOffset keepUntil, CancellationToken cancellationToken = default);
}
