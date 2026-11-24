using Ams.SharedKernel.Domain;

namespace Ams.Competitions.Contracts;

/// <summary>Raised once, the first time a (non cancelled) competition is seen by the sync. Delivered through the module outbox.</summary>
public sealed record CompetitionAnnounced(
    DateTimeOffset OccurredAt,
    string WcaId,
    string Name,
    string City,
    DateOnly StartDate,
    DateOnly EndDate,
    bool IsMadrid,
    string Url) : DomainEvent(OccurredAt);
