namespace Ams.Competitions.Contracts;

/// <summary>A competition as shown on the public site.</summary>
public sealed record CompetitionDto(
    string Id,
    string Name,
    string City,
    DateOnly StartDate,
    DateOnly EndDate,
    string Url,
    bool IsMadrid);

/// <summary>Body of <c>GET /api/competitions/upcoming</c>. <paramref name="LastSyncedAt"/> is null until the first sync stored a row.</summary>
public sealed record UpcomingCompetitionsResponse(
    string Scope,
    DateTimeOffset? LastSyncedAt,
    IReadOnlyList<CompetitionDto> Competitions);
