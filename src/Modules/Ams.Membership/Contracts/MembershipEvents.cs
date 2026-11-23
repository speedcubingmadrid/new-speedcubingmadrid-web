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
