using Ams.SharedKernel.Domain;

namespace Ams.Membership.Contracts;

/// <summary>A first paid period was opened for the account (join). Delivered through the Membership outbox.</summary>
public sealed record MembershipStarted(DateTimeOffset OccurredAt, Guid AccountId, DateTimeOffset PeriodStartsAt, DateTimeOffset PeriodEndsAt)
    : DomainEvent(OccurredAt);

/// <summary>A renewal added a contiguous period to an existing membership.</summary>
public sealed record MembershipRenewed(DateTimeOffset OccurredAt, Guid AccountId, DateTimeOffset PeriodStartsAt, DateTimeOffset PeriodEndsAt)
    : DomainEvent(OccurredAt);

/// <summary>A period ended with no successor. <paramref name="Cause"/> is <c>expired</c>, <c>cancelled</c> or <c>terminated</c> (board).</summary>
/// <param name="EndedAt">When the paid time ended (the period's <c>ends_at</c>), not when the job noticed.</param>
public sealed record MembershipEnded(DateTimeOffset OccurredAt, Guid AccountId, DateTimeOffset EndedAt, string Cause)
    : DomainEvent(OccurredAt);

/// <summary>
/// The account is being erased (right to erasure): published by the Membership step of <c>AccountErasureService</c>, in the
/// same transaction that deletes the membership data. Handlers delete what their module keeps of the account (League: the
/// Familiares requests; the scores stay, board decision 2026-12-31). An erasure that is run again publishes it again, so
/// handlers must be idempotent.
/// </summary>
public sealed record AccountErased(DateTimeOffset OccurredAt, Guid AccountId) : DomainEvent(OccurredAt);
