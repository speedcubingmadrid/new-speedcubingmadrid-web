namespace Ams.League.Domain;

// Inputs and outputs of the pure league engine (phase 2, D-081). No DB, HTTP, clock or randomness anywhere in Ams.League.Domain:
// every value comes in as a snapshot, so the same inputs always give the same result (technical spec "Liga AMS: algoritmos").

/// <summary>The two tracks of the league. Familiares is a single division with its own events and maximum points.</summary>
internal enum Track
{
    Standard,
    Family,
}

/// <summary>Competition category set by the board; the value is the points multiplier.</summary>
internal enum CompetitionCategory
{
    Bronze = 1,
    Silver = 2,
    Gold = 3,
}

/// <summary>World ranks of one person in one event (null = no result of that kind).</summary>
internal readonly record struct EventRanks(int? Average, int? Single);

/// <summary>The member's world ranks per WCA event id (only the events they have results in).</summary>
internal sealed record PersonRanks(string WcaId, IReadOnlyDictionary<string, EventRanks> Ranks);

/// <summary>Worst average and single rank per event among the members: the season snapshot used by every SOR AMS.</summary>
internal sealed record MaxRankings(IReadOnlyDictionary<string, int> Average, IReadOnlyDictionary<string, int> Single);

/// <summary>One membership period as instants (start inclusive, end exclusive).</summary>
internal readonly record struct MembershipSpan(DateTimeOffset Start, DateTimeOffset End);

/// <summary>Placement of one person in one round of one event of a competition (WCA <c>pos</c>).</summary>
internal sealed record RoundResult(string WcaId, int Position);

/// <summary>One round of an event; <paramref name="Order"/> grows from the first round to the final.</summary>
internal sealed record EventRound(string EventId, int Order, IReadOnlyList<RoundResult> Results);

/// <summary>What a competition is scored with for one track.</summary>
/// <param name="Events">The season's counted events for the track; other events held are ignored.</param>
/// <param name="MaxPoints">X (standard) or the Familiares maximum.</param>
internal sealed record ScoringRules(IReadOnlyCollection<string> Events, int MaxPoints, CompetitionCategory Category);

/// <summary>An eligible league participant of the track at the competition, with their SOR AMS of the season.</summary>
internal sealed record Entrant(string WcaId, int Division, long SorAms);

/// <summary>Result of one participant in one competition.</summary>
/// <param name="OverallPosition">Shown position among the track's participants (equal SOR share it).</param>
/// <param name="DivisionPosition">Shown position in the division (equal SOR share it).</param>
/// <param name="DivisionOrder">Order after the SOR AMS tie-break; the points follow it.</param>
/// <param name="TieBreakSorAms">SOR AMS that broke the tie (only when <paramref name="Tied"/>).</param>
/// <param name="FullTie">Equal SOR and equal SOR AMS: everyone in it gets the points of the highest place they share.</param>
internal sealed record CompetitionScore(
    string WcaId,
    int Division,
    int Sor,
    int OverallPosition,
    int DivisionPosition,
    int DivisionOrder,
    bool Tied,
    long? TieBreakSorAms,
    int Points,
    bool FullTie);

/// <summary>A participant of the season in a track, with the SOR AMS used during the season (start or mid-season join).</summary>
internal sealed record SeasonParticipant(string WcaId, int Division, long SorAms);

/// <summary>Movement at the end of the season (also shown during it as the promotion / relegation zone).</summary>
internal enum Movement
{
    Stay,
    Up,
    Down,
}

/// <summary>A row of the season standings.</summary>
/// <param name="Rank">Shared on equal points (SQL <c>RANK()</c>); the table order breaks it by SOR AMS.</param>
/// <param name="NextDivision">Division next season: one up or down, or a new division when the last one is split.</param>
internal sealed record Standing(
    string WcaId,
    int Division,
    int Points,
    int Rank,
    bool Tied,
    long SorAms,
    Movement Movement,
    int NextDivision);
