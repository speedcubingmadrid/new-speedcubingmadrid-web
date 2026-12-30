namespace Ams.League.Domain;

/// <summary>SOR AMS: the member's level, the sum of their world ranks over the season's events (lower is better).</summary>
internal static class SorAms
{
    /// <summary>
    /// Worst average and single rank per event among the members. An event where no member has a result of a kind takes the
    /// <paramref name="fallback"/> value given by the caller ("un ránking superior al peor a nivel nacional").
    /// </summary>
    public static MaxRankings MaxRankings(
        IReadOnlyCollection<string> events,
        IEnumerable<PersonRanks> members,
        IReadOnlyDictionary<string, EventRanks> fallback)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(fallback);
        var list = members.ToList();
        var average = new Dictionary<string, int>(StringComparer.Ordinal);
        var single = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            var ranks = list.Select(m => m.Ranks.TryGetValue(e, out var r) ? r : default).ToList();
            average[e] = ranks.Max(r => r.Average) ?? Required(fallback, e).Average ?? throw MissingFallback(e);
            single[e] = ranks.Max(r => r.Single) ?? Required(fallback, e).Single ?? throw MissingFallback(e);
        }

        return new MaxRankings(average, single);
    }

    /// <summary>
    /// Per event: the average rank when there is one; only a single: <c>maxAverage + singleRank</c>; nothing:
    /// <c>maxAverage + maxSingle + 1</c>. Summed over <paramref name="events"/>.
    /// </summary>
    public static long Of(IReadOnlyCollection<string> events, PersonRanks person, MaxRankings max)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(max);
        long total = 0;
        foreach (var e in events)
        {
            var maxAverage = max.Average[e];
            person.Ranks.TryGetValue(e, out var r);
            total += r switch
            {
                { Average: { } average } => average,
                { Single: { } single } => (long)maxAverage + single,
                _ => (long)maxAverage + max.Single[e] + 1,
            };
        }

        return total;
    }

    private static EventRanks Required(IReadOnlyDictionary<string, EventRanks> fallback, string e) =>
        fallback.TryGetValue(e, out var r) ? r : throw MissingFallback(e);

    private static InvalidOperationException MissingFallback(string e) =>
        new($"No member has a result in {e} and there is no fallback rank for it.");
}
