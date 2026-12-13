namespace Ams.Membership.Infrastructure;

/// <summary>Allowed values of <see cref="DeletionRequest"/> (mirrored by check constraints).</summary>
internal static class DeletionRequestValues
{
    public const string StatusOpen = "open";
    public const string StatusHandled = "handled";

    public const string OutcomeErased = "erased";
    public const string OutcomeRejected = "rejected";
    public const string OutcomeHandled = "handled";
}

/// <summary>
/// A member's request to have their data erased (membership.deletion_requests). The board answers it from the panel.
/// <see cref="Reason"/> is free text typed by the member: encrypted (purpose <c>Ams.Membership.deletion_requests.reason</c>).
/// </summary>
internal sealed class DeletionRequest
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    public string? Reason { get; set; }

    /// <summary><c>open</c> or <c>handled</c>. At most one open request per account (partial unique index).</summary>
    public string Status { get; set; } = DeletionRequestValues.StatusOpen;

    public DateTimeOffset? HandledAt { get; set; }

    /// <summary>Admin e-mail that closed the request (board personal data, like <c>audit_log.actor_email</c>).</summary>
    public string? HandledByEmail { get; set; }

    /// <summary><c>erased</c>, <c>rejected</c> or <c>handled</c>.</summary>
    public string? Outcome { get; set; }

    /// <summary>Board note about the decision. Must not contain personal data of the member.</summary>
    public string? HandledNote { get; set; }
}

internal static class RetentionKinds
{
    /// <summary>The account was warned that it will be deactivated for inactivity (a year without signing in).</summary>
    public const string DeactivationNotice = "deactivation_notice";

    /// <summary>The account was warned that it will be erased for inactivity.</summary>
    public const string InactiveAccount = "inactive_account";

    /// <summary>The account was erased (keeps erased accounts out of the retention candidate lists).</summary>
    public const string Erased = "erased";
}

/// <summary>
/// Marker that a retention warning was sent to an account (membership.retention_notices), so the retention job warns once and
/// erases only after the grace period. Holds ids and a date only.
/// </summary>
internal sealed class RetentionNotice
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>See <see cref="RetentionKinds"/>.</summary>
    public string Kind { get; set; } = string.Empty;

    public DateTimeOffset NotifiedAt { get; set; }
}
