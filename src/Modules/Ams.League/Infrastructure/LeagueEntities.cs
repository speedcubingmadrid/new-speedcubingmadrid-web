namespace Ams.League.Infrastructure;

// Tables of the league schema (phase 2, D-082). Snapshots (SOR AMS, max rankings) are never updated: recalculations start
// from them. competition_results and standings are derived and rewritten by every recalculation.

/// <summary>Status values of <see cref="Season"/>.</summary>
internal static class SeasonStatus
{
    /// <summary>Being configured; the start proposal (participants, divisions) may be computed and recomputed.</summary>
    public const string Draft = "draft";

    /// <summary>Started: competitions are scored, standings published.</summary>
    public const string Running = "running";

    /// <summary>The close proposal is computed (promotions, relegations); waiting for the board to confirm.</summary>
    public const string Closing = "closing";

    /// <summary>Closed; resulting divisions are final.</summary>
    public const string Closed = "closed";
}

/// <summary>Track values stored in the tables.</summary>
internal static class TrackCode
{
    public const string Standard = "standard";
    public const string Family = "family";
}

/// <summary>A league season (league.seasons).</summary>
internal sealed class Season
{
    public Guid Id { get; set; }

    /// <summary>Short public code used in URLs (<c>2027</c>).</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public DateOnly StartsOn { get; set; }

    public DateOnly EndsOn { get; set; }

    /// <summary>N: maximum people per division (the last one has no maximum).</summary>
    public int MaxPerDivision { get; set; }

    /// <summary>X: points of the first of a division, and the minimum size of a division.</summary>
    public int MaxPoints { get; set; }

    public int FamilyMaxPoints { get; set; }

    public List<string> Events { get; set; } = [];

    public List<string> FamilyEvents { get; set; } = [];

    public string Status { get; set; } = SeasonStatus.Draft;

    /// <summary>The start proposal ignored the previous divisions (board rebalance, reglamento 4).</summary>
    public bool Rebalanced { get; set; }

    /// <summary>Familiares is held (3 or more participants at the start).</summary>
    public bool FamilyHeld { get; set; }

    public DateTimeOffset? ProposedAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CloseProposedAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public uint Version { get; set; }
}

/// <summary>A competition counted by a season (league.season_competitions). Name and dates are copied for display.</summary>
internal sealed class SeasonCompetition
{
    public Guid SeasonId { get; set; }

    public string CompetitionId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public DateOnly StartDate { get; set; }

    public DateOnly EndDate { get; set; }

    /// <summary>1 Bronce, 2 Plata, 3 Oro (the points multiplier).</summary>
    public int Category { get; set; }

    /// <summary>Results snapshot (competitions.results_snapshots) used by the last processing; no cross-schema FK.</summary>
    public Guid? ResultsSnapshotId { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset AddedAt { get; set; }

    /// <summary>
    /// The board changed the category after the competition was processed: its points must be recomputed (a process job is
    /// queued at once; if another action is running, the nightly job does it). Cleared by processing.
    /// </summary>
    public bool RescorePending { get; set; }
}

/// <summary>
/// A Madrid competition the board took out of a season (league.removed_competitions): the nightly job does not add it again.
/// Adding it by hand deletes the row.
/// </summary>
internal sealed class RemovedCompetition
{
    public Guid SeasonId { get; set; }

    public string CompetitionId { get; set; } = string.Empty;

    public DateTimeOffset RemovedAt { get; set; }
}

/// <summary>A person in a season (league.participants).</summary>
internal sealed class Participant
{
    public Guid SeasonId { get; set; }

    public Guid AccountId { get; set; }

    public string WcaId { get; set; } = string.Empty;

    /// <summary>Public WCA name (shown in the public standings).</summary>
    public string Name { get; set; } = string.Empty;

    public string Track { get; set; } = TrackCode.Standard;

    public int Division { get; set; }

    /// <summary>SOR AMS used during the season (start or mid-season join snapshot of the track).</summary>
    public long SorAms { get; set; }

    /// <summary><c>start</c> or <c>mid_season_join</c>.</summary>
    public string JoinedAs { get; set; } = SorAmsKind.Start;

    public DateTimeOffset JoinedAt { get; set; }
}

/// <summary>Kinds of <see cref="SorAmsSnapshot"/>.</summary>
internal static class SorAmsKind
{
    public const string Start = "start";
    public const string MidSeasonJoin = "mid_season_join";
    public const string Close = "close";
}

/// <summary>A SOR AMS as calculated, with the ranks used (league.sor_ams_snapshots). Never updated.</summary>
internal sealed class SorAmsSnapshot
{
    public Guid Id { get; set; }

    public Guid SeasonId { get; set; }

    public Guid AccountId { get; set; }

    public string WcaId { get; set; } = string.Empty;

    public string Track { get; set; } = TrackCode.Standard;

    public string Kind { get; set; } = SorAmsKind.Start;

    public long Value { get; set; }

    /// <summary>World ranks used, per event: <c>{"333":{"average":123,"single":100}}</c>.</summary>
    public string Ranks { get; set; } = "{}";

    public Guid MaxRankingsSnapshotId { get; set; }

    public DateTimeOffset CalculatedAt { get; set; }
}

/// <summary>Worst member rank per event of a track (league.max_rankings_snapshots). Never updated.</summary>
internal sealed class MaxRankingsSnapshot
{
    public Guid Id { get; set; }

    public Guid SeasonId { get; set; }

    public string Track { get; set; } = TrackCode.Standard;

    /// <summary><c>start</c> or <c>close</c>.</summary>
    public string Kind { get; set; } = SorAmsKind.Start;

    /// <summary><c>{"333":{"average":5000,"single":4000}}</c>.</summary>
    public string Ranks { get; set; } = "{}";

    public DateTimeOffset CalculatedAt { get; set; }
}

/// <summary>Result of a participant in a season competition (league.competition_results). Rewritten on recalculation.</summary>
internal sealed class CompetitionResultRow
{
    public Guid SeasonId { get; set; }

    public string CompetitionId { get; set; } = string.Empty;

    public Guid AccountId { get; set; }

    public string WcaId { get; set; } = string.Empty;

    public string Track { get; set; } = TrackCode.Standard;

    public int Division { get; set; }

    public int Sor { get; set; }

    public int OverallPosition { get; set; }

    public int DivisionPosition { get; set; }

    public int DivisionOrder { get; set; }

    public bool Tied { get; set; }

    public long? TieBreakSorAms { get; set; }

    public int Points { get; set; }

    public bool FullTie { get; set; }
}

/// <summary>Season standings row (league.standings). Rewritten on recalculation; at the close it holds the movements.</summary>
internal sealed class StandingRow
{
    public Guid SeasonId { get; set; }

    public Guid AccountId { get; set; }

    public string WcaId { get; set; } = string.Empty;

    public string Track { get; set; } = TrackCode.Standard;

    public int Division { get; set; }

    public int Points { get; set; }

    public int Rank { get; set; }

    public bool Tied { get; set; }

    public long SorAms { get; set; }

    /// <summary><c>up</c>, <c>down</c> or <c>stay</c>.</summary>
    public string Movement { get; set; } = "stay";

    public int NextDivision { get; set; }
}

/// <summary>Manual points adjustment by the board (league.manual_adjustments).</summary>
internal sealed class ManualAdjustment
{
    public Guid Id { get; set; }

    public Guid SeasonId { get; set; }

    public Guid AccountId { get; set; }

    public int Points { get; set; }

    public string Reason { get; set; } = string.Empty;

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A member who asked not to take part in the league (league.opt_outs); kept across seasons until removed.</summary>
internal sealed class OptOut
{
    public Guid AccountId { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Cache of the WCA personal ranks (league.person_ranks), refreshed after 6 hours.</summary>
internal sealed class PersonRanksCache
{
    public string WcaId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>World ranks per event, same shape as <see cref="SorAmsSnapshot.Ranks"/>.</summary>
    public string Ranks { get; set; } = "{}";

    /// <summary>Personal records per event (bests and ranks, <see cref="Ams.Wca.WcaEventRecord"/>) for the Familiares profile.</summary>
    public string Records { get; set; } = "{}";

    /// <summary>Number of WCA competitions; null when fetched before it was stored (the profile then refetches).</summary>
    public int? CompetitionCount { get; set; }

    /// <summary>The WCA answered 404 for this WCA ID.</summary>
    public bool NotFound { get; set; }

    public DateTimeOffset FetchedAt { get; set; }
}

/// <summary>Kinds of <see cref="LeagueJob"/>.</summary>
internal static class LeagueJobKind
{
    public const string StartProposal = "start_proposal";
    public const string ProcessCompetition = "process_competition";
    public const string CloseProposal = "close_proposal";
    public const string Rescore = "rescore";
    public const string Nightly = "nightly";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        StartProposal, ProcessCompetition, CloseProposal, Rescore, Nightly,
    };
}

/// <summary>Status values of <see cref="LeagueJob"/>.</summary>
internal static class LeagueJobStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}

/// <summary>
/// A board action run in the background (league.jobs): start or close proposal, processing a competition, rescoring the
/// season. The panel polls it; one active job per season.
/// </summary>
internal sealed class LeagueJob
{
    public Guid Id { get; set; }

    public Guid SeasonId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string? CompetitionId { get; set; }

    /// <summary><c>rebalance</c> for a start proposal, <c>refresh</c> for a competition.</summary>
    public bool Flag { get; set; }

    public string Status { get; set; } = LeagueJobStatus.Queued;

    public string? ErrorCode { get; set; }

    /// <summary>Small JSON summary of the outcome (sizes, people scored).</summary>
    public string? Summary { get; set; }

    public Guid? RequestedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>Kinds of <see cref="FamilyRequest"/>.</summary>
internal static class FamilyRequestKind
{
    public const string Join = "join";
    public const string Leave = "leave";
}

/// <summary>Status values of <see cref="FamilyRequest"/>.</summary>
internal static class FamilyRequestStatus
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// A request to join or leave Familiares (league.family_requests), made in "Mi cuenta" by the member or a guardian and
/// resolved by the board. An approved request decides the track from its effective season on (until a later one).
/// </summary>
internal sealed class FamilyRequest
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string Kind { get; set; } = FamilyRequestKind.Join;

    public string Status { get; set; } = FamilyRequestStatus.Pending;

    /// <summary>Free text of the member (who they are related to); personal data, never logged.</summary>
    public string? Comment { get; set; }

    /// <summary>Real account that sent it: the member, or a guardian acting as the member.</summary>
    public Guid? RequestedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Season the change applies from (approved only).</summary>
    public Guid? EffectiveSeasonId { get; set; }

    /// <summary>Reason sent to the member (rejected only).</summary>
    public string? Reason { get; set; }

    public Guid? ResolvedBy { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }
}

/// <summary>A "Vincula tu cuenta de la WCA" reminder sent to a member without a WCA ID (league.wca_reminders).</summary>
internal sealed class WcaReminder
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>The Madrid competition that triggered it; null when the board sent it from the panel.</summary>
    public string? CompetitionId { get; set; }

    public DateTimeOffset SentAt { get; set; }

    /// <summary>Board account that sent it from the panel; null for the nightly job.</summary>
    public Guid? SentBy { get; set; }
}

/// <summary>What the nightly job already did for a Madrid competition (league.competition_reminders).</summary>
internal sealed class CompetitionReminder
{
    public string CompetitionId { get; set; } = string.Empty;

    /// <summary>When the reminders went out (3 days after the end).</summary>
    public DateTimeOffset? RemindedAt { get; set; }

    /// <summary>When its new WCA IDs were compared with the members' names (once the results are published).</summary>
    public DateTimeOffset? MatchedAt { get; set; }
}

/// <summary>Status values of <see cref="WcaMatch"/>.</summary>
internal static class WcaMatchStatus
{
    public const string Pending = "pending";
    public const string Dismissed = "dismissed";
}

/// <summary>
/// A "¿Eres tú?" match (league.wca_matches): a new WCA ID of a Madrid competition whose public name looks like a member
/// without a WCA ID. Only an e-mail is sent; nothing is linked. Deleted when the account gets a WCA ID or is erased.
/// </summary>
internal sealed class WcaMatch
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string WcaId { get; set; } = string.Empty;

    /// <summary>Public WCA name of the WCA ID.</summary>
    public string WcaName { get; set; } = string.Empty;

    public string CompetitionId { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public string Status { get; set; } = WcaMatchStatus.Pending;

    public DateTimeOffset? DismissedAt { get; set; }

    public Guid? DismissedBy { get; set; }
}
