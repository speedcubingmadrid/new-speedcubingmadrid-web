using System.Text.Json;
using Ams.League.Contracts;
using Ams.League.Infrastructure;
using Ams.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ams.League.Application;

/// <summary>A league job as the panel sees it.</summary>
internal sealed record LeagueJobView(
    Guid Id,
    string Kind,
    string? CompetitionId,
    string Status,
    string? ErrorCode,
    string? Summary,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt);

/// <summary>
/// Board actions that may call the WCA run as background jobs (league.jobs + <see cref="ILeagueJobScheduler"/>): one active
/// job per season. The outcome (summary or error code) is stored on the row for the panel to poll.
/// </summary>
internal sealed partial class LeagueJobService(
    LeagueDbContext db,
    ILeagueJobScheduler scheduler,
    SeasonSetupService setup,
    SeasonScoringService scoring,
    LeagueNightlyService nightly,
    TimeProvider time,
    ILogger<LeagueJobService> logger)
{
    /// <summary>A queued or running job older than this no longer blocks new ones (a lost worker).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(2);

    public async Task<Result<LeagueJobView>> EnqueueAsync(Guid seasonId, string kind, string? competitionId, bool flag, Guid? by, CancellationToken ct)
    {
        if (!await db.Seasons.AnyAsync(s => s.Id == seasonId, ct))
        {
            return Result.Failure<LeagueJobView>(SeasonSetupService.NotFound);
        }

        var now = time.GetUtcNow();
        var since = now - StaleAfter;
        if (await db.Jobs.AnyAsync(j => j.SeasonId == seasonId
                && (j.Status == LeagueJobStatus.Queued || j.Status == LeagueJobStatus.Running) && j.CreatedAt > since, ct))
        {
            return Result.Failure<LeagueJobView>(Error.Conflict("league_job_running", "Another action of this season is running."));
        }

        var job = new LeagueJob
        {
            Id = Guid.CreateVersion7(),
            SeasonId = seasonId,
            Kind = kind,
            CompetitionId = competitionId,
            Flag = flag,
            RequestedBy = by,
            CreatedAt = now,
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        scheduler.Enqueue(job.Id);
        return Result.Success(View(job));
    }

    /// <summary>True while the running season has an action queued or running ("no participa" must be able to queue a rescore).</summary>
    public Task<bool> RunningSeasonBusyAsync(CancellationToken ct)
    {
        var since = time.GetUtcNow() - StaleAfter;
        return db.Jobs.AnyAsync(j => (j.Status == LeagueJobStatus.Queued || j.Status == LeagueJobStatus.Running) && j.CreatedAt > since
            && db.Seasons.Any(s => s.Id == j.SeasonId && s.Status == SeasonStatus.Running), ct);
    }

    public async Task<LeagueJobView?> GetAsync(Guid jobId, CancellationToken ct) =>
        await db.Jobs.AsNoTracking().Where(j => j.Id == jobId).Select(j => View(j)).FirstOrDefaultAsync(ct);

    public async Task RunAsync(Guid jobId, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null || job.Status != LeagueJobStatus.Queued)
        {
            return;
        }

        job.Status = LeagueJobStatus.Running;
        job.StartedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);

        (string? Error, object? Summary) outcome;
        try
        {
            outcome = job.Kind switch
            {
                LeagueJobKind.StartProposal => Outcome(await setup.ProposeStartAsync(job.SeasonId, job.Flag, ct)),
                LeagueJobKind.ProcessCompetition => Outcome(await scoring.ProcessCompetitionAsync(job.SeasonId, job.CompetitionId!, job.Flag, ct)),
                LeagueJobKind.CloseProposal => Outcome(await scoring.ProposeCloseAsync(job.SeasonId, ct)),
                LeagueJobKind.Rescore => Outcome(await scoring.RescoreAsync(job.SeasonId, ct)),
                LeagueJobKind.Nightly => Outcome(await nightly.RunAsync(job.SeasonId, ct)),
                _ => ("job_kind_unknown", null),
            };
        }
        catch (HttpRequestException ex)
        {
            LogFailed(ex, job.Id, job.Kind);
            outcome = ("wca_unavailable", null);
        }
#pragma warning disable CA1031 // The outcome of any failure is stored for the panel; the job must not be retried blindly.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogFailed(ex, job.Id, job.Kind);
            outcome = ex is TimeoutException or TaskCanceledException ? ("wca_unavailable", null) : ("job_failed", null);
        }

        db.ChangeTracker.Clear();
        await db.Jobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, outcome.Error is null ? LeagueJobStatus.Succeeded : LeagueJobStatus.Failed)
            .SetProperty(j => j.ErrorCode, outcome.Error)
            .SetProperty(j => j.Summary, outcome.Summary is null ? null : JsonSerializer.Serialize(outcome.Summary, PersonRanksProvider.Json))
            .SetProperty(j => j.FinishedAt, time.GetUtcNow()), CancellationToken.None);
    }

    internal static LeagueJobView View(LeagueJob j) =>
        new(j.Id, j.Kind, j.CompetitionId, j.Status, j.ErrorCode, j.Summary, j.CreatedAt, j.FinishedAt);

    private static (string?, object?) Outcome<T>(Result<T> result) =>
        result.IsSuccess ? (null, result.Value) : (result.Error.Code, null);

    private static (string?, object?) Outcome(Result result) => (result.IsSuccess ? null : result.Error.Code, null);

    [LoggerMessage(Level = LogLevel.Error, Message = "League job {JobId} ({Kind}) failed")]
    private partial void LogFailed(Exception ex, Guid jobId, string kind);
}

/// <summary>Fallback scheduler without Hangfire: runs the job on a thread-pool task in its own scope.</summary>
internal sealed partial class InProcessLeagueJobScheduler(IServiceScopeFactory scopes, ILogger<InProcessLeagueJobScheduler> logger) : ILeagueJobScheduler
{
    public void Enqueue(Guid jobId) => _ = Task.Run(async () =>
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ILeagueApi>().RunJobAsync(jobId, CancellationToken.None);
        }
#pragma warning disable CA1031 // Background task: log, never crash the process.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(ex, jobId);
        }
    });

    [LoggerMessage(Level = LogLevel.Error, Message = "League job {JobId} could not run")]
    private partial void LogFailed(Exception ex, Guid jobId);
}
