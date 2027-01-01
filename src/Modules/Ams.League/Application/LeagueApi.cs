using Ams.League.Contracts;
using Ams.League.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.League.Application;

internal sealed partial class LeagueApi(
    SeasonScoringService scoring,
    LeagueJobService jobs,
    LeagueNightlyService nightly,
    WcaReminderService reminders,
    LeagueDbContext db,
    ILogger<LeagueApi> logger) : ILeagueApi
{
    public async Task<bool> ProcessCompetitionAsync(Guid seasonId, string competitionId, bool refresh, CancellationToken cancellationToken) =>
        (await scoring.ProcessCompetitionAsync(seasonId, competitionId, refresh, cancellationToken)).IsSuccess;

    public Task RunJobAsync(Guid jobId, CancellationToken cancellationToken) => jobs.RunAsync(jobId, cancellationToken);

    public async Task RunNightlyAsync(CancellationToken cancellationToken)
    {
        await nightly.AddMadridCompetitionsAsync(cancellationToken);
        try
        {
            await reminders.RunNightlyAsync(cancellationToken);
        }
#pragma warning disable CA1031 // The reminders must not stop the league job of the night.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogRemindersFailed(ex);
        }

        var running = await db.Seasons.AsNoTracking()
            .Where(s => s.Status == SeasonStatus.Running)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (running is not { } seasonId)
        {
            return;
        }

        var queued = await jobs.EnqueueAsync(seasonId, LeagueJobKind.Nightly, null, false, null, cancellationToken);
        if (queued.IsFailure)
        {
            LogSkipped(queued.Error.Code);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "League nightly skipped tonight: {Code}")]
    private partial void LogSkipped(string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "League nightly: the WCA reminders and matches failed; tried again the next night")]
    private partial void LogRemindersFailed(Exception ex);
}
