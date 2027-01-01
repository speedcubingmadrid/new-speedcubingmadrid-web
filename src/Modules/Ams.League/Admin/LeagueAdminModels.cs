using Ams.League.Application;

namespace Ams.League.Admin;

/// <summary>Body to create or update a season. Events default to the 17 of the Liga AMS 2026 and 333/222/pyram.</summary>
internal sealed record SeasonBody(
    string Code,
    string Name,
    DateOnly StartsOn,
    DateOnly EndsOn,
    int MaxPerDivision,
    int MaxPoints,
    int FamilyMaxPoints,
    IReadOnlyList<string>? Events = null,
    IReadOnlyList<string>? FamilyEvents = null);

/// <summary>A season in the list.</summary>
internal sealed record SeasonListItem(
    Guid Id,
    string Code,
    string Name,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string Status,
    int Participants,
    int Competitions);

/// <summary>A competition of the season with its processing state. <c>RescorePending</c>: the category changed after processing and the points are being recomputed.</summary>
internal sealed record SeasonCompetitionItem(
    string CompetitionId,
    string Name,
    DateOnly StartDate,
    DateOnly EndDate,
    string Category,
    DateTimeOffset? ProcessedAt,
    int Scored,
    int FullTies,
    bool RescorePending = false);

/// <summary>Everything the season screen needs at once.</summary>
internal sealed record SeasonDetail(
    Guid Id,
    string Code,
    string Name,
    DateOnly StartsOn,
    DateOnly EndsOn,
    int MaxPerDivision,
    int MaxPoints,
    int FamilyMaxPoints,
    IReadOnlyList<string> Events,
    IReadOnlyList<string> FamilyEvents,
    string Status,
    bool Rebalanced,
    bool FamilyHeld,
    DateTimeOffset? ProposedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CloseProposedAt,
    DateTimeOffset? ClosedAt,
    IReadOnlyList<int> DivisionSizes,
    int FamilyParticipants,
    IReadOnlyList<SeasonCompetitionItem> Competitions,
    LeagueJobView? LastJob);

/// <summary>A participant with their standing (points, rank and movement are null until the season has standings).</summary>
internal sealed record ParticipantItem(
    Guid AccountId,
    string WcaId,
    string Name,
    string Track,
    int Division,
    long SorAms,
    string JoinedAs,
    int? Points,
    int? Rank,
    bool Tied,
    string? Movement,
    int? NextDivision);

/// <summary>A participant's result in one competition.</summary>
internal sealed record CompetitionResultItem(
    Guid AccountId,
    string WcaId,
    string Name,
    string Track,
    int Division,
    int Sor,
    int OverallPosition,
    int DivisionPosition,
    int DivisionOrder,
    bool Tied,
    long? TieBreakSorAms,
    int Points,
    bool FullTie);

/// <summary>A manual points adjustment.</summary>
internal sealed record AdjustmentItem(Guid Id, Guid AccountId, string WcaId, string Name, int Points, string Reason, DateTimeOffset CreatedAt);

/// <summary>A Madrid competition inside the season dates, and whether it is already in the season.</summary>
internal sealed record CandidateCompetition(string Id, string Name, string City, DateOnly StartDate, DateOnly EndDate, bool Cancelled, bool Added);

internal sealed record CategoryBody(string Category);

internal sealed record StartProposalBody(bool Rebalance);

internal sealed record ProcessBody(bool Refresh);

internal sealed record AdjustmentBody(Guid AccountId, int Points, string Reason);

internal sealed record OptOutBody(string WcaId);

internal sealed record CreatedSeason(Guid Id);

/// <summary>Approve a Familiares request from this season (running or draft).</summary>
internal sealed record FamilyApproveBody(Guid SeasonId);

/// <summary>Reject a Familiares request; the reason is sent to the member.</summary>
internal sealed record FamilyRejectBody(string? Reason);

/// <summary><c>POST /wca-pending/remind</c>: the members to remind; null = every member without a WCA account linked.</summary>
internal sealed record WcaRemindBody(IReadOnlyList<Guid>? AccountIds = null);
