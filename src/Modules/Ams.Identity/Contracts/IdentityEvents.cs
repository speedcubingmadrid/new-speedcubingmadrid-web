using Ams.SharedKernel.Domain;

namespace Ams.Identity.Contracts;

/// <summary>An account got a WCA ID through the WCA sign-in (link, sign-up or the nightly check). Delivered through the Identity outbox.</summary>
public sealed record WcaLinked(DateTimeOffset OccurredAt, Guid AccountId, string WcaId) : DomainEvent(OccurredAt);

/// <summary>A WCA account without WCA ID (never competed) was linked; <see cref="WcaLinked"/> follows when the WCA assigns the ID.</summary>
public sealed record WcaAccountLinked(DateTimeOffset OccurredAt, Guid AccountId, int WcaUserId) : DomainEvent(OccurredAt);
