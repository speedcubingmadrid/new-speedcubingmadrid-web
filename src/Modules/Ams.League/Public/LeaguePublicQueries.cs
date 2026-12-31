using Ams.Identity.Contracts;
using Ams.League.Admin;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.League.Public;

/// <summary>
/// Read models of the public league pages and of "Mi cuenta". Only what the reglamento makes public: the WCA name and ID
/// (public on the WCA), points, positions and movements. Draft seasons are hidden.
/// </summary>
internal sealed class LeaguePublicQueries(LeagueDbContext db, IIdentityApi identity)
{
    private static readonly string[] Visible = [SeasonStatus.Running, SeasonStatus.Closing, SeasonStatus.Closed];

    public async Task<IReadOnlyList<PublicSeason>> SeasonsAsync(CancellationToken ct)
    {
        var seasons = await db.Seasons.AsNoTracking().Where(s => Visible.Contains(s.Status)).OrderByDescending(s => s.StartsOn).ToListAsync(ct);
        var current = CurrentOf(seasons);
        return [.. seasons.Select(s => ToPublic(s, s.Id == current?.Id))];
    }

    public async Task<PublicStandings?> StandingsAsync(string? code, string track, CancellationToken ct)
    {
        if (await FindAsync(code, ct) is not { } found)
        {
            return null;
        }

        var (season, isCurrent) = found;
        var rows = await (
            from p in db.Participants.AsNoTracking()
            where p.SeasonId == season.Id && p.Track == track
            join st in db.Standings.AsNoTracking() on new { p.SeasonId, p.AccountId } equals new { st.SeasonId, st.AccountId } into sts
            from st in sts.DefaultIfEmpty()
            select new { p.Name, p.WcaId, p.Division, p.SorAms, Standing = st })
            .ToListAsync(ct);
        var divisions = rows
            .GroupBy(r => r.Division)
            .OrderBy(g => g.Key)
            .Select(g => new PublicDivision(
                g.Key,
                Title(track, g.Key),
                [.. g.OrderByDescending(r => r.Standing?.Points ?? 0)
                    .ThenBy(r => r.Standing?.SorAms ?? r.SorAms)
                    .ThenBy(r => r.WcaId, StringComparer.Ordinal)
                    .Select(r => new PublicStandingRow(
                        r.Standing?.Rank ?? 1,
                        r.Name,
                        r.WcaId,
                        r.Standing?.Points ?? 0,
                        r.Standing?.Tied ?? false,
                        r.Standing is { Tied: true } t ? t.SorAms : null,
                        r.Standing?.Movement ?? "stay"))]))
            .ToList();
        var competitions = await db.SeasonCompetitions.AsNoTracking().Where(c => c.SeasonId == season.Id).OrderBy(c => c.StartDate).ToListAsync(ct);
        var updated = competitions.Max(c => c.ProcessedAt) ?? season.StartedAt;
        return new PublicStandings(
            ToPublic(season, isCurrent),
            track,
            updated,
            [.. competitions.Select(c => new PublicCompetition(c.CompetitionId, c.Name, c.StartDate, LeagueAdminQueries.CategoryName((CompetitionCategory)c.Category), c.ProcessedAt is not null))],
            divisions);
    }

    public async Task<PublicCompetitionResults?> CompetitionAsync(string code, string competitionId, string track, CancellationToken ct)
    {
        if (await FindAsync(code, ct) is not { } found)
        {
            return null;
        }

        var (season, isCurrent) = found;
        var competition = await db.SeasonCompetitions.AsNoTracking().FirstOrDefaultAsync(c => c.SeasonId == season.Id && c.CompetitionId == competitionId, ct);
        if (competition is null)
        {
            return null;
        }

        var names = await db.Participants.AsNoTracking().Where(p => p.SeasonId == season.Id).ToDictionaryAsync(p => p.AccountId, p => p.Name, ct);
        var rows = await db.CompetitionResults.AsNoTracking()
            .Where(r => r.SeasonId == season.Id && r.CompetitionId == competitionId && r.Track == track)
            .ToListAsync(ct);
        var divisions = rows
            .Where(r => names.ContainsKey(r.AccountId))
            .GroupBy(r => r.Division)
            .OrderBy(g => g.Key)
            .Select(g => new PublicResultDivision(
                g.Key,
                Title(track, g.Key),
                [.. g.OrderBy(r => r.DivisionOrder).Select(r => new PublicResultRow(
                    r.DivisionPosition, names[r.AccountId], r.WcaId, r.Sor, r.Points, r.Tied, r.Tied ? r.TieBreakSorAms : null, r.FullTie))]))
            .ToList();
        return new PublicCompetitionResults(
            ToPublic(season, isCurrent),
            track,
            new PublicCompetition(competition.CompetitionId, competition.Name, competition.StartDate, LeagueAdminQueries.CategoryName((CompetitionCategory)competition.Category), competition.ProcessedAt is not null),
            divisions);
    }

    /// <summary>The account's league in the current season (the running one, or the last one played).</summary>
    public async Task<MyLeague> MineAsync(Guid accountId, CancellationToken ct)
    {
        var seasons = await db.Seasons.AsNoTracking().Where(s => Visible.Contains(s.Status)).ToListAsync(ct);
        if (CurrentOf(seasons) is not { } season)
        {
            return Empty("no_season", null);
        }

        var me = await db.Participants.AsNoTracking().FirstOrDefaultAsync(p => p.SeasonId == season.Id && p.AccountId == accountId, ct);
        if (me is null)
        {
            var status = await db.OptOuts.AnyAsync(o => o.AccountId == accountId, ct) ? "opted_out"
                : !(await identity.GetWcaIdsAsync(ct)).ContainsKey(accountId) ? "no_wca_id"
                : "not_participating";
            return Empty(status, ToPublic(season, true));
        }

        var standing = await db.Standings.AsNoTracking().FirstOrDefaultAsync(s => s.SeasonId == season.Id && s.AccountId == accountId, ct);
        var size = await db.Participants.CountAsync(p => p.SeasonId == season.Id && p.Track == me.Track && p.Division == me.Division, ct);
        var results = await (
            from r in db.CompetitionResults.AsNoTracking()
            where r.SeasonId == season.Id && r.AccountId == accountId
            join c in db.SeasonCompetitions.AsNoTracking() on new { r.SeasonId, r.CompetitionId } equals new { c.SeasonId, c.CompetitionId }
            orderby c.StartDate
            select new { c.CompetitionId, c.Name, c.StartDate, c.Category, r.Sor, r.DivisionPosition, r.Points, r.Tied })
            .ToListAsync(ct);
        return new MyLeague(
            "participating",
            ToPublic(season, true),
            me.Track,
            me.Division,
            size,
            standing?.Rank,
            standing?.Points ?? 0,
            standing?.Tied ?? false,
            standing?.Movement,
            [.. results.Select(r => new MyCompetitionResult(
                r.CompetitionId, r.Name, r.StartDate, LeagueAdminQueries.CategoryName((CompetitionCategory)r.Category), r.Sor, r.DivisionPosition, r.Points, r.Tied))]);
    }

    /// <summary>Standings of a season as CSV rows (panel export): both tracks, by division and rank.</summary>
    public async Task<(Season Season, IReadOnlyList<string[]> Rows)?> ExportAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.AsNoTracking().FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return null;
        }

        var rows = new List<string[]>();
        foreach (var track in new[] { TrackCode.Standard, TrackCode.Family })
        {
            var standings = await StandingsAsync(season.Code, track, ct);
            foreach (var division in standings?.Divisions ?? [])
            {
                rows.AddRange(division.Rows.Select(r => new[]
                {
                    division.Title,
                    r.Rank.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    r.Name,
                    r.WcaId,
                    r.Points.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    r.Tied ? "sí" : string.Empty,
                    r.Movement switch { "up" => "sube", "down" => "baja", _ => string.Empty },
                }));
            }
        }

        return (season, rows);
    }

    private async Task<(Season Season, bool IsCurrent)?> FindAsync(string? code, CancellationToken ct)
    {
        var seasons = await db.Seasons.AsNoTracking().Where(s => Visible.Contains(s.Status)).ToListAsync(ct);
        var current = CurrentOf(seasons);
        var season = string.IsNullOrEmpty(code) ? current : seasons.FirstOrDefault(s => s.Code == code);
        return season is null ? null : (season, season.Id == current?.Id);
    }

    /// <summary>The running (or closing) season, else the last closed one.</summary>
    private static Season? CurrentOf(IReadOnlyCollection<Season> seasons) =>
        seasons.FirstOrDefault(s => s.Status is SeasonStatus.Running or SeasonStatus.Closing)
        ?? seasons.Where(s => s.Status == SeasonStatus.Closed).MaxBy(s => s.StartsOn);

    private static PublicSeason ToPublic(Season s, bool current) => new(s.Code, s.Name, s.StartsOn, s.EndsOn, s.Status, s.FamilyHeld, current);

    private static string Title(string track, int division) => track == TrackCode.Family ? "Familiares" : $"División {division}";

    private static MyLeague Empty(string status, PublicSeason? season) => new(status, season, null, null, null, null, null, false, null, []);
}
