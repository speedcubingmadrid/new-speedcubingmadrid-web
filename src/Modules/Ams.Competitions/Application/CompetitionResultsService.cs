using System.Text.Json;
using Ams.Competitions.Contracts;
using Ams.Competitions.Domain;
using Ams.Competitions.Infrastructure;
using Ams.Wca;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Competitions.Application;

/// <summary>Competitions and their results for the League (phase 2): stored rows first, the WCA only when missing or asked.</summary>
internal sealed partial class CompetitionResultsService(
    CompetitionsDbContext db,
    IWcaClient wca,
    MadridDetector madrid,
    TimeProvider time,
    ILogger<CompetitionResultsService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CompetitionInfo?> GetCompetitionAsync(string id, bool fetchIfUnknown, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var row = await db.Competitions.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (row is null && fetchIfUnknown && await wca.GetCompetitionAsync(id, ct) is { } source)
        {
            row = Competition.CreateFrom(source, madrid.IsMadrid(source), time.GetUtcNow());
            db.Competitions.Add(row);
            await db.SaveChangesAsync(ct);
        }

        return row is null ? null : Info(row);
    }

    public async Task<IReadOnlyList<CompetitionInfo>> ListAsync(DateOnly from, DateOnly to, bool madridOnly, CancellationToken ct)
    {
        var rows = await db.Competitions.AsNoTracking()
            .Where(c => c.StartDate >= from && c.StartDate <= to && (!madridOnly || c.IsMadrid))
            .OrderBy(c => c.StartDate).ThenBy(c => c.Id)
            .ToListAsync(ct);
        return rows.Select(Info).ToList();
    }

    public async Task<CompetitionResults?> GetResultsAsync(string id, bool refresh, CancellationToken ct)
    {
        var competition = await GetCompetitionAsync(id, fetchIfUnknown: true, ct);
        if (competition is null || competition.IsCancelled)
        {
            return null;
        }

        if (!refresh)
        {
            var stored = await db.ResultsSnapshots.AsNoTracking()
                .Where(s => s.CompetitionId == id)
                .OrderByDescending(s => s.FetchedAt)
                .FirstOrDefaultAsync(ct);
            if (stored is not null)
            {
                return ToResults(stored);
            }
        }

        var fetched = await wca.GetCompetitionResultsAsync(id, ct);
        if (fetched.Count == 0)
        {
            return null;
        }

        var snapshot = new ResultsSnapshot
        {
            Id = Guid.CreateVersion7(),
            CompetitionId = id,
            Payload = JsonSerializer.Serialize(Normalize(fetched), Json),
            ResultCount = fetched.Count,
            FetchedAt = time.GetUtcNow(),
        };
        db.ResultsSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
        LogStored(id, fetched.Count);
        return ToResults(snapshot);
    }

    /// <summary>Rounds grouped per event and round type, ordered by event then round; places ordered by position.</summary>
    internal static List<ResultRound> Normalize(IEnumerable<WcaResult> results) => results
        .GroupBy(r => (r.EventId, r.RoundTypeId))
        .Select(g => new ResultRound(
            g.Key.EventId,
            g.Key.RoundTypeId,
            WcaRoundTypes.Order(g.Key.RoundTypeId),
            g.OrderBy(r => r.Position).ThenBy(r => r.WcaId, StringComparer.Ordinal)
                .Select(r => new ResultPlace(r.WcaId, r.Position)).ToList()))
        .OrderBy(r => r.EventId, StringComparer.Ordinal)
        .ThenBy(r => r.Order)
        .ToList();

    private static CompetitionResults ToResults(ResultsSnapshot s) => new(
        s.Id,
        s.CompetitionId,
        s.FetchedAt,
        JsonSerializer.Deserialize<List<ResultRound>>(s.Payload, Json) ?? []);

    private static CompetitionInfo Info(Competition c) =>
        new(c.Id, c.Name, c.City, c.StartDate, c.EndDate, c.IsMadrid, c.IsCancelled, c.PublicUrl);

    [LoggerMessage(Level = LogLevel.Information, Message = "Results of {CompetitionId} stored: {Count} lines")]
    private partial void LogStored(string competitionId, int count);
}
