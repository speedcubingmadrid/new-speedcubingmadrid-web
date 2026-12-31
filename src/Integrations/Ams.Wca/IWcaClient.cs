namespace Ams.Wca;

public interface IWcaClient
{
    /// <summary>All upcoming competitions of a country (every page), cancelled ones skipped.</summary>
    Task<IReadOnlyList<WcaCompetition>> GetUpcomingCompetitionsAsync(
        string countryIso2, DateOnly start, CancellationToken cancellationToken) =>
        GetUpcomingCompetitionsAsync(countryIso2, start, includeCancelled: false, cancellationToken);

    /// <summary>
    /// All competitions of a country starting on or after <paramref name="start"/>. Order is not guaranteed.
    /// Cancelled competitions (<c>cancelled_at</c> set) are returned only when <paramref name="includeCancelled"/>.
    /// </summary>
    Task<IReadOnlyList<WcaCompetition>> GetUpcomingCompetitionsAsync(
        string countryIso2, DateOnly start, bool includeCancelled, CancellationToken cancellationToken);

    /// <summary>One competition by WCA id, or null when it does not exist (404).</summary>
    Task<WcaCompetition?> GetCompetitionAsync(string id, CancellationToken cancellationToken);

    /// <summary>The WCA ID of a WCA user by numeric id (public <c>/users/{id}</c>): null when the person has not competed yet or the user does not exist.</summary>
    Task<string?> GetUserWcaIdAsync(int userId, CancellationToken cancellationToken);

    /// <summary>Official results of a competition, or an empty list while they are not published (also 404).</summary>
    Task<IReadOnlyList<WcaResult>> GetCompetitionResultsAsync(string competitionId, CancellationToken cancellationToken);

    /// <summary>Public WCA name and world ranks per event of a person (<c>/persons/{wcaId}</c>), or null when the WCA ID does not exist.</summary>
    Task<WcaPersonRanks?> GetPersonRanksAsync(string wcaId, CancellationToken cancellationToken);
}
