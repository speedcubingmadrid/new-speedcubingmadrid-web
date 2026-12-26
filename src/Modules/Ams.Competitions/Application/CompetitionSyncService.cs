using Ams.Competitions.Contracts;
using Ams.Competitions.Domain;
using Ams.Competitions.Infrastructure;
using Ams.Wca;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Competitions.Application;

internal sealed record CompetitionSyncResult(int Fetched, int Added, int Updated, int NewlyCancelled);

/// <summary>
/// Mirrors the upcoming Spanish WCA competitions into <c>competitions.competitions</c>. Idempotent upsert by WCA id:
/// rows are updated in place (never deleted), cancelled competitions keep their row, new ones raise <see cref="CompetitionAnnounced"/>
/// (written to the outbox in the same transaction as the row).
/// </summary>
internal sealed partial class CompetitionSyncService(
    CompetitionsDbContext db,
    IWcaClient wca,
    MadridDetector madrid,
    UpcomingCompetitionsCache cache,
    TimeProvider time,
    ILogger<CompetitionSyncService> logger) : ICompetitionsApi
{
    public const string CountryIso2 = "ES";

    public async Task SyncAsync(CancellationToken cancellationToken) => _ = await RunAsync(cancellationToken);

    public async Task<DateOnly?> LastMadridCompetitionEndAsync(DateOnly today, CancellationToken cancellationToken) =>
        await db.Competitions.AsNoTracking()
            .Where(c => c.IsMadrid && c.CancelledAt == null && c.EndDate < today)
            .MaxAsync(c => (DateOnly?)c.EndDate, cancellationToken);

    public async Task<CompetitionSyncResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var today = MadridClock.Today(time);

        // Everything is fetched before touching the database: when the WCA is down nothing changes.
        var fetched = (await wca.GetUpcomingCompetitionsAsync(CountryIso2, today, includeCancelled: true, cancellationToken))
            .GroupBy(c => c.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

        var ids = fetched.Select(c => c.Id).ToList();
        var existing = await db.Competitions
            .Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, StringComparer.Ordinal, cancellationToken);

        int added = 0, updated = 0, newlyCancelled = 0;
        foreach (var source in fetched)
        {
            var isMadrid = madrid.IsMadrid(source);
            if (existing.TryGetValue(source.Id, out var row))
            {
                var wasCancelled = row.IsCancelled;
                row.Apply(source, isMadrid, now);
                updated++;
                if (!wasCancelled && row.IsCancelled)
                {
                    newlyCancelled++;
                }
            }
            else
            {
                db.Competitions.Add(Competition.CreateFrom(source, isMadrid, now));
                added++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        cache.Invalidate();
        LogSynced(fetched.Count, added, updated, newlyCancelled);
        return new CompetitionSyncResult(fetched.Count, added, updated, newlyCancelled);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Competitions synced: fetched {Fetched}, added {Added}, updated {Updated}, newly cancelled {Cancelled}")]
    private partial void LogSynced(int fetched, int added, int updated, int cancelled);
}
