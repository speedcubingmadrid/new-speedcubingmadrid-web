namespace Ams.Wca;

/// <summary>One line of a competition's official results (<c>/competitions/{id}/results</c>): a person's place in one round.</summary>
/// <param name="RoundTypeId">WCA round type (<c>1</c>, <c>2</c>, <c>3</c>, <c>f</c>, combined <c>d</c>/<c>e</c>/<c>g</c>/<c>c</c>,
/// <c>0</c>/<c>h</c> qualification, <c>b</c> B-final).</param>
public sealed record WcaResult(string EventId, string RoundTypeId, int Position, string WcaId);

/// <summary>Public name and world ranks per event of a person (<c>/persons/{wcaId}</c>).</summary>
public sealed record WcaPersonRanks(string Name, IReadOnlyDictionary<string, WcaEventRanks> Ranks);

/// <summary>World ranks of a person in one event (null = no result of that kind).</summary>
public sealed record WcaEventRanks(int? AverageWorldRank, int? SingleWorldRank);

/// <summary>Round order of the WCA round types (the WCA <c>round_types.rank</c>): first rounds low, the final highest.</summary>
public static class WcaRoundTypes
{
    private static readonly Dictionary<string, int> Ranks = new(StringComparer.Ordinal)
    {
        ["h"] = 10, ["0"] = 19, ["d"] = 20, ["1"] = 29, ["b"] = 39, ["2"] = 50,
        ["e"] = 59, ["g"] = 70, ["3"] = 79, ["c"] = 90, ["f"] = 99,
    };

    /// <summary>The order of a round type; unknown types sort before every known one (0).</summary>
    public static int Order(string roundTypeId) => Ranks.TryGetValue(roundTypeId, out var r) ? r : 0;
}
