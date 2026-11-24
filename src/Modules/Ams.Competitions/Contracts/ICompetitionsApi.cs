namespace Ams.Competitions.Contracts;

/// <summary>Public surface of the Competitions module (what the host and other modules may call).</summary>
public interface ICompetitionsApi
{
    /// <summary>
    /// Pulls the upcoming Spanish competitions from the WCA and upserts them (idempotent). Used by the
    /// <see cref="CompetitionsJobs.SyncJobId"/> recurring job. Throws when the WCA is unreachable, leaving the data untouched.
    /// </summary>
    Task SyncAsync(CancellationToken cancellationToken);
}
