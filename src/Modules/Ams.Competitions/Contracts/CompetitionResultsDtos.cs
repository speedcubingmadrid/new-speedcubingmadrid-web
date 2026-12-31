namespace Ams.Competitions.Contracts;

/// <summary>A competition as other modules see it (the League).</summary>
public sealed record CompetitionInfo(
    string Id,
    string Name,
    string City,
    DateOnly StartDate,
    DateOnly EndDate,
    bool IsMadrid,
    bool IsCancelled,
    string Url);

/// <summary>A person's place in a round (WCA <c>pos</c>).</summary>
public sealed record ResultPlace(string WcaId, int Position);

/// <summary>One round of an event; <paramref name="Order"/> grows from the first round to the final (WCA round type rank).</summary>
public sealed record ResultRound(string EventId, string RoundTypeId, int Order, IReadOnlyList<ResultPlace> Places);

/// <summary>
/// The stored results of a competition: a fixed snapshot. It is fetched once when the results are published and never again
/// unless a refresh is asked for explicitly, which stores a new snapshot (the old ones stay).
/// </summary>
public sealed record CompetitionResults(Guid SnapshotId, string CompetitionId, DateTimeOffset FetchedAt, IReadOnlyList<ResultRound> Rounds);
