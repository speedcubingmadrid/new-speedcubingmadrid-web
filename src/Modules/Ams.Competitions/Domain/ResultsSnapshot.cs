namespace Ams.Competitions.Domain;

/// <summary>
/// Official results of a competition as fetched from the WCA (competitions.results_snapshots). Never updated: a forced refresh
/// adds a new row. <see cref="Payload"/> holds the normalized rounds (event, round type, order, place, WCA ID) and nothing else.
/// </summary>
internal sealed class ResultsSnapshot
{
    public Guid Id { get; set; }

    public string CompetitionId { get; set; } = string.Empty;

    /// <summary><c>results</c> (the WCA results API).</summary>
    public string Source { get; set; } = "results";

    public string Payload { get; set; } = "[]";

    public int ResultCount { get; set; }

    public DateTimeOffset FetchedAt { get; set; }
}
