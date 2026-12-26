namespace Ams.Competitions.Contracts;

/// <summary>Public surface of the Competitions module (what the host and other modules may call).</summary>
public interface ICompetitionsApi
{
    /// <summary>
    /// Pulls the upcoming Spanish competitions from the WCA and upserts them (idempotent). Used by the
    /// <see cref="CompetitionsJobs.SyncJobId"/> recurring job. Throws when the WCA is unreachable, leaving the data untouched.
    /// </summary>
    Task SyncAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Last day of the most recent Madrid competition (not cancelled) that ended before <paramref name="today"/>, or null when none is
    /// known. Used to show the "link your WCA account" notice again after a Madrid competition (phase 1).
    /// </summary>
    Task<DateOnly?> LastMadridCompetitionEndAsync(DateOnly today, CancellationToken cancellationToken);
}
