namespace Ams.League.Public;

/// <summary>A season shown on the web (draft seasons are never public).</summary>
internal sealed record PublicSeason(string Code, string Name, DateOnly StartsOn, DateOnly EndsOn, string Status, bool FamilyHeld, bool Current);

internal sealed record PublicCompetition(string Id, string Name, DateOnly StartDate, string Category, bool Processed);

/// <summary>One row of the season standings. <c>SorAms</c> only when tied (the tooltip of the tie).</summary>
internal sealed record PublicStandingRow(int Rank, string Name, string WcaId, int Points, bool Tied, long? SorAms, string Movement);

internal sealed record PublicDivision(int Division, string Title, IReadOnlyList<PublicStandingRow> Rows);

/// <summary>Season standings of one track. <c>UpdatedAt</c>: last competition processed (or the start).</summary>
internal sealed record PublicStandings(
    PublicSeason Season,
    string Track,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<PublicCompetition> Competitions,
    IReadOnlyList<PublicDivision> Divisions);

internal sealed record PublicResultRow(int Position, string Name, string WcaId, int Sor, int Points, bool Tied, long? TieBreakSorAms, bool FullTie);

internal sealed record PublicResultDivision(int Division, string Title, IReadOnlyList<PublicResultRow> Rows);

internal sealed record PublicCompetitionResults(
    PublicSeason Season,
    string Track,
    PublicCompetition Competition,
    IReadOnlyList<PublicResultDivision> Divisions);

/// <summary>
/// "Mi cuenta → Liga". <c>Status</c>: participating, no_season, no_wca_id, opted_out, not_participating. <c>Family</c>:
/// Familiares requests (filled by the endpoint).
/// </summary>
internal sealed record MyLeague(
    string Status,
    PublicSeason? Season,
    string? Track,
    int? Division,
    int? DivisionSize,
    int? Rank,
    int? Points,
    bool Tied,
    string? Movement,
    IReadOnlyList<MyCompetitionResult> Results,
    Ams.League.Application.MyFamily? Family = null);

internal sealed record MyCompetitionResult(string CompetitionId, string Name, DateOnly StartDate, string Category, int Sor, int Position, int Points, bool Tied);

/// <summary>A Familiares request from "Mi cuenta": <c>join</c> or <c>leave</c>, with an optional comment (who the member is related to).</summary>
internal sealed record FamilyRequestBody(string? Kind, string? Comment);
