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

    /// <summary>
    /// A competition by WCA id. When it is not stored yet and <paramref name="fetchIfUnknown"/>, it is fetched from the WCA and
    /// stored (any country). Null when it does not exist.
    /// </summary>
    Task<CompetitionInfo?> GetCompetitionAsync(string id, bool fetchIfUnknown, CancellationToken cancellationToken);

    /// <summary>Stored competitions starting between <paramref name="startFrom"/> and <paramref name="startTo"/> (inclusive), cancelled ones included.</summary>
    Task<IReadOnlyList<CompetitionInfo>> ListAsync(DateOnly startFrom, DateOnly startTo, bool madridOnly, CancellationToken cancellationToken);

    /// <summary>
    /// The latest results snapshot of a competition. Without a snapshot (or with <paramref name="refresh"/>) the results are
    /// fetched from the WCA and stored as a new snapshot. Null when the competition is unknown or cancelled, or the results are
    /// not published yet. Throws when the WCA is unreachable.
    /// </summary>
    Task<CompetitionResults?> GetResultsAsync(string id, bool refresh, CancellationToken cancellationToken);
}
