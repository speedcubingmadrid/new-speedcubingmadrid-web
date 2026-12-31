namespace Ams.League.Contracts;

/// <summary>Public surface of the League module (what the host and its jobs may call).</summary>
public interface ILeagueApi
{
    /// <summary>
    /// Scores one competition of a running season from its stored results (fetched from the WCA the first time, or again with
    /// <paramref name="refresh"/>) and rewrites the standings. Returns false when there is nothing to do yet (results not
    /// published, season not running).
    /// </summary>
    Task<bool> ProcessCompetitionAsync(Guid seasonId, string competitionId, bool refresh, CancellationToken cancellationToken);

    /// <summary>
    /// The <see cref="LeagueJobs.NightlyJobId"/> recurring job: adds the Madrid competitions to draft and running seasons, then
    /// queues the <c>nightly</c> league job of the running season (joins and leaves, rescore, finished competitions). Skipped
    /// for the night when a board action of that season is in progress.
    /// </summary>
    Task RunNightlyAsync(CancellationToken cancellationToken);

    /// <summary>Runs a queued league job (board action). Failures are stored on the job row, not thrown.</summary>
    Task RunJobAsync(Guid jobId, CancellationToken cancellationToken);
}

/// <summary>Job identifiers of the League module.</summary>
public static class LeagueJobs
{
    public const string NightlyJobId = "league-nightly";

    /// <summary>Every day at 01:45 (Europe/Madrid): after the competitions sync (01:15) and the WCA ID check (01:30).</summary>
    public const string NightlyCron = "45 1 * * *";
}
