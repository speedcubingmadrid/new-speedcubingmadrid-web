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

    /// <summary>Runs a queued league job (board action). Failures are stored on the job row, not thrown.</summary>
    Task RunJobAsync(Guid jobId, CancellationToken cancellationToken);
}
