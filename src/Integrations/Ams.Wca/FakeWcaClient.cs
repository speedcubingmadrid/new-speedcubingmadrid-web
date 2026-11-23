namespace Ams.Wca.Testing;

/// <summary>In-memory <see cref="IWcaClient"/> for other modules' tests. No network.</summary>
public sealed class FakeWcaClient : IWcaClient
{
    private readonly List<WcaCompetition> _competitions = [];

    public IReadOnlyList<WcaCompetition> Competitions => _competitions;

    /// <summary>When set, every call throws it (simulates WCA being down).</summary>
    public Exception? FailWith { get; set; }

    public int CallCount { get; private set; }

    public FakeWcaClient Add(params WcaCompetition[] competitions)
    {
        _competitions.AddRange(competitions);
        return this;
    }

    public Task<IReadOnlyList<WcaCompetition>> GetUpcomingCompetitionsAsync(
        string countryIso2, DateOnly start, CancellationToken cancellationToken) =>
        GetUpcomingCompetitionsAsync(countryIso2, start, includeCancelled: false, cancellationToken);

    public Task<IReadOnlyList<WcaCompetition>> GetUpcomingCompetitionsAsync(
        string countryIso2, DateOnly start, bool includeCancelled, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CallCount++;
        if (FailWith is not null)
        {
            throw FailWith;
        }

        IReadOnlyList<WcaCompetition> result = _competitions
            .Where(c => string.Equals(c.CountryIso2, countryIso2, StringComparison.OrdinalIgnoreCase)
                        && c.StartDate >= start
                        && (includeCancelled || !c.IsCancelled))
            .ToList();
        return Task.FromResult(result);
    }

    public Task<WcaCompetition?> GetCompetitionAsync(string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CallCount++;
        if (FailWith is not null)
        {
            throw FailWith;
        }

        return Task.FromResult(_competitions.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal)));
    }
}
