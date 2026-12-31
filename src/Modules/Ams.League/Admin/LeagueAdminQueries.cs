using Ams.Competitions.Contracts;
using Ams.League.Application;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.League.Admin;

/// <summary>Read models of the league panel. Names are the public WCA names stored with the participants.</summary>
internal sealed class LeagueAdminQueries(LeagueDbContext db, ICompetitionsApi competitions)
{
    public async Task<IReadOnlyList<SeasonListItem>> SeasonsAsync(CancellationToken ct) =>
        await db.Seasons.AsNoTracking()
            .OrderByDescending(s => s.StartsOn)
            .Select(s => new SeasonListItem(
                s.Id,
                s.Code,
                s.Name,
                s.StartsOn,
                s.EndsOn,
                s.Status,
                db.Participants.Count(p => p.SeasonId == s.Id),
                db.SeasonCompetitions.Count(c => c.SeasonId == s.Id)))
            .ToListAsync(ct);

    public async Task<SeasonDetail?> SeasonAsync(Guid id, CancellationToken ct)
    {
        var s = await db.Seasons.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null)
        {
            return null;
        }

        var participants = await db.Participants.AsNoTracking().Where(p => p.SeasonId == id).Select(p => new { p.Track, p.Division }).ToListAsync(ct);
        var counts = await db.CompetitionResults.AsNoTracking()
            .Where(r => r.SeasonId == id)
            .GroupBy(r => r.CompetitionId)
            .Select(g => new { g.Key, Scored = g.Count(), FullTies = g.Count(r => r.FullTie) })
            .ToDictionaryAsync(x => x.Key, ct);
        var comps = await db.SeasonCompetitions.AsNoTracking().Where(c => c.SeasonId == id).OrderBy(c => c.StartDate).ToListAsync(ct);
        var lastJob = await db.Jobs.AsNoTracking().Where(j => j.SeasonId == id).OrderByDescending(j => j.CreatedAt).FirstOrDefaultAsync(ct);
        return new SeasonDetail(
            s.Id,
            s.Code,
            s.Name,
            s.StartsOn,
            s.EndsOn,
            s.MaxPerDivision,
            s.MaxPoints,
            s.FamilyMaxPoints,
            s.Events,
            s.FamilyEvents,
            s.Status,
            s.Rebalanced,
            s.FamilyHeld,
            s.ProposedAt,
            s.StartedAt,
            s.CloseProposedAt,
            s.ClosedAt,
            participants.Where(p => p.Track == TrackCode.Standard).GroupBy(p => p.Division).OrderBy(g => g.Key).Select(g => g.Count()).ToList(),
            participants.Count(p => p.Track == TrackCode.Family),
            comps.Select(c => new SeasonCompetitionItem(
                c.CompetitionId,
                c.Name,
                c.StartDate,
                c.EndDate,
                CategoryName((CompetitionCategory)c.Category),
                c.ProcessedAt,
                counts.TryGetValue(c.CompetitionId, out var n) ? n.Scored : 0,
                counts.TryGetValue(c.CompetitionId, out var m) ? m.FullTies : 0,
                c.RescorePending)).ToList(),
            lastJob is null ? null : LeagueJobService.View(lastJob));
    }

    public async Task<IReadOnlyList<ParticipantItem>> ParticipantsAsync(Guid seasonId, CancellationToken ct)
    {
        var rows = await (
            from p in db.Participants.AsNoTracking()
            where p.SeasonId == seasonId
            join st in db.Standings.AsNoTracking() on new { p.SeasonId, p.AccountId } equals new { st.SeasonId, st.AccountId } into sts
            from st in sts.DefaultIfEmpty()
            select new { p, st })
            .ToListAsync(ct);
        return rows
            .OrderBy(r => r.p.Track == TrackCode.Family ? 1 : 0)
            .ThenBy(r => r.p.Division)
            .ThenByDescending(r => r.st == null ? 0 : r.st.Points)
            .ThenBy(r => r.p.SorAms)
            .ThenBy(r => r.p.WcaId, StringComparer.Ordinal)
            .Select(r => new ParticipantItem(
                r.p.AccountId,
                r.p.WcaId,
                r.p.Name,
                r.p.Track,
                r.p.Division,
                r.p.SorAms,
                r.p.JoinedAs,
                r.st?.Points,
                r.st?.Rank,
                r.st?.Tied ?? false,
                r.st?.Movement,
                r.st?.NextDivision))
            .ToList();
    }

    public async Task<IReadOnlyList<CompetitionResultItem>> ResultsAsync(Guid seasonId, string competitionId, CancellationToken ct)
    {
        var names = await db.Participants.AsNoTracking().Where(p => p.SeasonId == seasonId).ToDictionaryAsync(p => p.AccountId, p => p.Name, ct);
        var rows = await db.CompetitionResults.AsNoTracking()
            .Where(r => r.SeasonId == seasonId && r.CompetitionId == competitionId)
            .ToListAsync(ct);
        return rows
            .OrderBy(r => r.Track == TrackCode.Family ? 1 : 0).ThenBy(r => r.Division).ThenBy(r => r.DivisionOrder)
            .Select(r => new CompetitionResultItem(
                r.AccountId,
                r.WcaId,
                names.GetValueOrDefault(r.AccountId, r.WcaId),
                r.Track,
                r.Division,
                r.Sor,
                r.OverallPosition,
                r.DivisionPosition,
                r.DivisionOrder,
                r.Tied,
                r.TieBreakSorAms,
                r.Points,
                r.FullTie))
            .ToList();
    }

    public async Task<IReadOnlyList<AdjustmentItem>> AdjustmentsAsync(Guid seasonId, CancellationToken ct)
    {
        var people = await db.Participants.AsNoTracking().Where(p => p.SeasonId == seasonId).ToDictionaryAsync(p => p.AccountId, ct);
        var rows = await db.ManualAdjustments.AsNoTracking().Where(a => a.SeasonId == seasonId).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        return rows
            .Select(a => new AdjustmentItem(
                a.Id,
                a.AccountId,
                people.TryGetValue(a.AccountId, out var p) ? p.WcaId : string.Empty,
                people.TryGetValue(a.AccountId, out var q) ? q.Name : string.Empty,
                a.Points,
                a.Reason,
                a.CreatedAt))
            .ToList();
    }

    public async Task<IReadOnlyList<CandidateCompetition>?> CandidatesAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.AsNoTracking().FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return null;
        }

        var added = await db.SeasonCompetitions.AsNoTracking().Where(c => c.SeasonId == seasonId).Select(c => c.CompetitionId).ToListAsync(ct);
        var list = await competitions.ListAsync(season.StartsOn, season.EndsOn, madridOnly: true, ct);
        return list
            .Select(c => new CandidateCompetition(c.Id, c.Name, c.City, c.StartDate, c.EndDate, c.IsCancelled, added.Contains(c.Id)))
            .ToList();
    }

    public static string CategoryName(CompetitionCategory category) => category switch
    {
        CompetitionCategory.Gold => "gold",
        CompetitionCategory.Silver => "silver",
        _ => "bronze",
    };

    public static CompetitionCategory? ParseCategory(string? value) => value switch
    {
        "bronze" => CompetitionCategory.Bronze,
        "silver" => CompetitionCategory.Silver,
        "gold" => CompetitionCategory.Gold,
        _ => null,
    };
}
