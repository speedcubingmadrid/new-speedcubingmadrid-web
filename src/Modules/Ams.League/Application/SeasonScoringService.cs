using Ams.Competitions.Contracts;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Membership.Contracts;
using Ams.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Span = Ams.League.Domain.MembershipSpan;

namespace Ams.League.Application;

/// <summary>Summary of a processed competition.</summary>
internal sealed record ProcessedCompetition(int Scored, int FullTies);

/// <summary>
/// Scoring of a running season (phase 2): processing a competition from its stored results snapshot, the standings, manual
/// adjustments and the close (close SOR AMS, promotions and relegations proposal, then confirm). Every write of a
/// recalculation happens in one transaction; the public pages only read the stored rows.
/// </summary>
internal sealed partial class SeasonScoringService(
    LeagueDbContext db,
    ICompetitionsApi competitions,
    IMembershipApi membership,
    PersonRanksProvider ranks,
    TimeProvider time,
    ILogger<SeasonScoringService> logger)
{
    /// <summary>
    /// Scores one competition of a running season: results snapshot (fetched once, or again with <paramref name="refresh"/>),
    /// eligible participants per track, engine, stored results, then the standings.
    /// </summary>
    public async Task<Result<ProcessedCompetition>> ProcessCompetitionAsync(Guid seasonId, string competitionId, bool refresh, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure<ProcessedCompetition>(SeasonSetupService.NotFound);
        }

        if (season.Status != SeasonStatus.Running)
        {
            return Result.Failure<ProcessedCompetition>(Error.Conflict("season_not_running", "Only a running season scores competitions."));
        }

        var row = await db.SeasonCompetitions.FirstOrDefaultAsync(c => c.SeasonId == seasonId && c.CompetitionId == competitionId, ct);
        if (row is null)
        {
            return Result.Failure<ProcessedCompetition>(Error.NotFound("competition_not_in_season", "The competition is not in the season."));
        }

        var results = await competitions.GetResultsAsync(competitionId, refresh, ct);
        if (results is null)
        {
            return Result.Failure<ProcessedCompetition>(Error.Conflict("results_not_published", "The WCA has not published the results yet."));
        }

        var participants = await db.Participants.AsNoTracking().Where(p => p.SeasonId == seasonId).ToListAsync(ct);
        var firstDay = MadridTime.StartOfDay(row.StartDate);
        var spans = await membership.GetMembershipSpansAsync(participants.Select(p => p.AccountId).ToList(), firstDay.AddHours(-49), ct);
        var eligible = participants
            .Where(p => spans.TryGetValue(p.AccountId, out var s)
                && Eligibility.WasMemberAt(s.Select(x => new Span(x.StartsAt, x.EndsAt)), firstDay))
            .ToList();
        var rounds = results.Rounds
            .Select(r => new EventRound(r.EventId, r.Order, r.Places.Select(p => new RoundResult(p.WcaId, p.Position)).ToList()))
            .ToList();

        var scores = new List<(Participant P, CompetitionScore S)>();
        foreach (var track in new[] { TrackCode.Standard, TrackCode.Family })
        {
            if (track == TrackCode.Family && !season.FamilyHeld)
            {
                continue;
            }

            var members = eligible.Where(p => p.Track == track).ToDictionary(p => p.WcaId, StringComparer.Ordinal);
            var rules = new ScoringRules(
                track == TrackCode.Family ? season.FamilyEvents : season.Events,
                track == TrackCode.Family ? season.FamilyMaxPoints : season.MaxPoints,
                (CompetitionCategory)row.Category);
            scores.AddRange(CompetitionScoring
                .Score(rules, rounds, members.Values.Select(p => new Entrant(p.WcaId, p.Division, p.SorAms)))
                .Select(s => (members[s.WcaId], s)));
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Detach<CompetitionResultRow>();
        await db.CompetitionResults.Where(r => r.SeasonId == seasonId && r.CompetitionId == competitionId).ExecuteDeleteAsync(ct);
        db.CompetitionResults.AddRange(scores.Select(x => new CompetitionResultRow
        {
            SeasonId = seasonId,
            CompetitionId = competitionId,
            AccountId = x.P.AccountId,
            WcaId = x.P.WcaId,
            Track = x.P.Track,
            Division = x.S.Division,
            Sor = x.S.Sor,
            OverallPosition = x.S.OverallPosition,
            DivisionPosition = x.S.DivisionPosition,
            DivisionOrder = x.S.DivisionOrder,
            Tied = x.S.Tied,
            TieBreakSorAms = x.S.TieBreakSorAms,
            Points = x.S.Points,
            FullTie = x.S.FullTie,
        }));
        row.ResultsSnapshotId = results.SnapshotId;
        row.ProcessedAt = time.GetUtcNow();
        row.RescorePending = false;
        await db.SaveChangesAsync(ct);
        await WriteStandingsAsync(season, closeTieBreak: null, ct);
        await tx.CommitAsync(ct);
        LogProcessed(competitionId, scores.Count);
        return Result.Success(new ProcessedCompetition(scores.Count, scores.Count(x => x.S.FullTie)));
    }

    /// <summary>
    /// Reprocesses every processed competition of a running season from its stored snapshot (no WCA call), then the standings.
    /// Used after a participant leaves (opt-out) or joins, which changes everyone's division positions.
    /// </summary>
    public async Task<Result<ProcessedCompetition>> RescoreAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.AsNoTracking().FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure<ProcessedCompetition>(SeasonSetupService.NotFound);
        }

        if (season.Status != SeasonStatus.Running)
        {
            return Result.Failure<ProcessedCompetition>(Error.Conflict("season_not_running", "Only a running season is rescored."));
        }

        var processed = await db.SeasonCompetitions.AsNoTracking()
            .Where(c => c.SeasonId == seasonId && c.ProcessedAt != null)
            .OrderBy(c => c.StartDate)
            .Select(c => c.CompetitionId)
            .ToListAsync(ct);
        int scored = 0, fullTies = 0;
        foreach (var id in processed)
        {
            var result = await ProcessCompetitionAsync(seasonId, id, refresh: false, ct);
            if (result.IsFailure)
            {
                return result;
            }

            scored += result.Value.Scored;
            fullTies += result.Value.FullTies;
        }

        if (processed.Count == 0)
        {
            var standings = await RecalculateStandingsAsync(seasonId, ct);
            if (standings.IsFailure)
            {
                return Result.Failure<ProcessedCompetition>(standings.Error);
            }
        }

        return Result.Success(new ProcessedCompetition(scored, fullTies));
    }

    /// <summary>Rewrites the standings of a running season from the stored competition results and adjustments.</summary>
    public async Task<Result> RecalculateStandingsAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure(SeasonSetupService.NotFound);
        }

        if (season.Status != SeasonStatus.Running)
        {
            return Result.Failure(Error.Conflict("season_not_running", "Only a running season is recalculated."));
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await WriteStandingsAsync(season, closeTieBreak: null, ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>Adds a manual points adjustment (positive or negative) with its reason, then recalculates the standings.</summary>
    public async Task<Result> AdjustAsync(Guid seasonId, Guid accountId, int points, string reason, Guid? by, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure(SeasonSetupService.NotFound);
        }

        if (season.Status != SeasonStatus.Running)
        {
            return Result.Failure(Error.Conflict("season_not_running", "Adjustments only on a running season."));
        }

        reason = reason?.Trim() ?? string.Empty;
        if (points == 0 || Math.Abs(points) > 10_000 || reason.Length is < 3 or > 500)
        {
            return Result.Failure(Error.Validation("adjustment_invalid", "Points other than 0 and a reason of 3-500 characters."));
        }

        if (!await db.Participants.AnyAsync(p => p.SeasonId == seasonId && p.AccountId == accountId, ct))
        {
            return Result.Failure(Error.NotFound("participant_not_found", "The person does not take part in this season."));
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.ManualAdjustments.Add(new ManualAdjustment
        {
            Id = Guid.CreateVersion7(),
            SeasonId = seasonId,
            AccountId = accountId,
            Points = points,
            Reason = reason,
            CreatedBy = by,
            CreatedAt = time.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        await WriteStandingsAsync(season, closeTieBreak: null, ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Close proposal: close SOR AMS snapshots of the standard participants (fresh WCA ranks, close max rankings), then the
    /// standings with the promotions decided by it. The season stays in <c>closing</c> until confirmed; it can be recomputed.
    /// </summary>
    public async Task<Result> ProposeCloseAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure(SeasonSetupService.NotFound);
        }

        if (season.Status is not (SeasonStatus.Running or SeasonStatus.Closing))
        {
            return Result.Failure(Error.Conflict("season_not_running", "Only a running season can be closed."));
        }

        var participants = await db.Participants.AsNoTracking().Where(p => p.SeasonId == seasonId).ToListAsync(ct);
        var personRanks = await ranks.GetAsync(participants.Select(p => p.WcaId), ct);
        var now = time.GetUtcNow();
        var max = SorAms.MaxRankings(season.Events, personRanks.Values.Select(r => r.ToEngine()), SeasonSetupService.ZeroFallback(season.Events));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SorAmsSnapshots.Where(s => s.SeasonId == seasonId && s.Kind == SorAmsKind.Close).ExecuteDeleteAsync(ct);
        await db.MaxRankingsSnapshots.Where(s => s.SeasonId == seasonId && s.Kind == SorAmsKind.Close).ExecuteDeleteAsync(ct);
        var maxRow = new MaxRankingsSnapshot
        {
            Id = Guid.CreateVersion7(),
            SeasonId = seasonId,
            Track = TrackCode.Standard,
            Kind = SorAmsKind.Close,
            Ranks = SeasonSetupService.SerializeMax(max),
            CalculatedAt = now,
        };
        db.MaxRankingsSnapshots.Add(maxRow);
        var tieBreak = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var p in participants.Where(p => p.Track == TrackCode.Standard))
        {
            var person = personRanks[p.WcaId];
            var value = SorAms.Of(season.Events, person.ToEngine(), max);
            tieBreak[p.WcaId] = value;
            db.SorAmsSnapshots.Add(new SorAmsSnapshot
            {
                Id = Guid.CreateVersion7(),
                SeasonId = seasonId,
                AccountId = p.AccountId,
                WcaId = p.WcaId,
                Track = TrackCode.Standard,
                Kind = SorAmsKind.Close,
                Value = value,
                Ranks = SeasonSetupService.SerializeRanks(person, season.Events),
                MaxRankingsSnapshotId = maxRow.Id,
                CalculatedAt = now,
            });
        }

        season.Status = SeasonStatus.Closing;
        season.CloseProposedAt = now;
        await db.SaveChangesAsync(ct);
        await WriteStandingsAsync(season, tieBreak, ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>Confirms the close proposal: the standings and their next divisions become final.</summary>
    public async Task<Result> ConfirmCloseAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure(SeasonSetupService.NotFound);
        }

        if (season.Status != SeasonStatus.Closing)
        {
            return Result.Failure(Error.Conflict("season_no_close_proposal", "Compute the close proposal first."));
        }

        season.Status = SeasonStatus.Closed;
        season.ClosedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    private async Task WriteStandingsAsync(Season season, IReadOnlyDictionary<string, long>? closeTieBreak, CancellationToken ct)
    {
        var participants = await db.Participants.AsNoTracking().Where(p => p.SeasonId == season.Id).ToListAsync(ct);
        var points = await db.CompetitionResults.AsNoTracking()
            .Where(r => r.SeasonId == season.Id)
            .GroupBy(r => r.AccountId)
            .Select(g => new { g.Key, Points = g.Sum(r => r.Points) })
            .ToListAsync(ct);
        var adjustments = await db.ManualAdjustments.AsNoTracking()
            .Where(a => a.SeasonId == season.Id)
            .GroupBy(a => a.AccountId)
            .Select(g => new { g.Key, Points = g.Sum(a => a.Points) })
            .ToListAsync(ct);
        var byAccount = participants.ToDictionary(p => p.AccountId);
        var total = participants.ToDictionary(p => p.WcaId, _ => 0, StringComparer.Ordinal);
        foreach (var x in points.Concat(adjustments).Where(x => byAccount.ContainsKey(x.Key)))
        {
            total[byAccount[x.Key].WcaId] += x.Points;
        }

        var byWca = participants.ToDictionary(p => p.WcaId, StringComparer.Ordinal);
        Detach<StandingRow>();
        await db.Standings.Where(s => s.SeasonId == season.Id).ExecuteDeleteAsync(ct);
        foreach (var (code, track) in new[] { (TrackCode.Standard, Track.Standard), (TrackCode.Family, Track.Family) })
        {
            var rows = Domain.Standings.Compute(
                track,
                participants.Where(p => p.Track == code).Select(p => new SeasonParticipant(p.WcaId, p.Division, p.SorAms)),
                total,
                season.MaxPerDivision,
                season.MaxPoints,
                closeTieBreak);
            db.Standings.AddRange(rows.Select(s => new StandingRow
            {
                SeasonId = season.Id,
                AccountId = byWca[s.WcaId].AccountId,
                WcaId = s.WcaId,
                Track = code,
                Division = s.Division,
                Points = s.Points,
                Rank = s.Rank,
                Tied = s.Tied,
                SorAms = s.SorAms,
                Movement = s.Movement.ToString().ToLowerInvariant(),
                NextDivision = s.NextDivision,
            }));
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Rows written by an earlier step of the same scope (a rescore or the nightly job processes several competitions) stay
    /// tracked; they are deleted in bulk and written again, so the old instances are let go first.
    /// </summary>
    private void Detach<T>()
        where T : class
    {
        foreach (var entry in db.ChangeTracker.Entries<T>().ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "League competition {CompetitionId} processed: {Scored} scored")]
    private partial void LogProcessed(string competitionId, int scored);
}
