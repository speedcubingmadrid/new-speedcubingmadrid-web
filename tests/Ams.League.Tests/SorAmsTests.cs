using Ams.League.Domain;

namespace Ams.League.Tests;

public class SorAmsTests
{
    private static readonly string[] Events = ["333", "333bf"];

    private static PersonRanks Person(string id, params (string Event, int? Average, int? Single)[] ranks) =>
        new(id, ranks.ToDictionary(r => r.Event, r => new EventRanks(r.Average, r.Single)));

    private static readonly Dictionary<string, EventRanks> NoFallback = new()
    {
        ["333"] = new EventRanks(null, null),
        ["333bf"] = new EventRanks(null, null),
    };

    [Fact]
    public void Max_rankings_are_the_worst_member_rank_per_event_and_kind()
    {
        var max = SorAms.MaxRankings(Events, [
            Person("A", ("333", 100, 80), ("333bf", null, 900)),
            Person("B", ("333", 5000, 4000)),
        ], new Dictionary<string, EventRanks> { ["333"] = new(null, null), ["333bf"] = new(20000, 30000) });

        Assert.Equal(5000, max.Average["333"]);
        Assert.Equal(4000, max.Single["333"]);
        Assert.Equal(20000, max.Average["333bf"]); // no member has a bf average: the fallback
        Assert.Equal(900, max.Single["333bf"]);
    }

    [Fact]
    public void Max_rankings_without_member_results_or_fallback_throw()
    {
        Assert.Throws<InvalidOperationException>(() => SorAms.MaxRankings(Events, [Person("A", ("333", 1, 1))], NoFallback));
    }

    [Fact]
    public void Average_counts_when_present_single_adds_to_max_average_nothing_adds_both_plus_one()
    {
        var max = new MaxRankings(
            new Dictionary<string, int> { ["333"] = 5000, ["333bf"] = 2000 },
            new Dictionary<string, int> { ["333"] = 4000, ["333bf"] = 3000 });

        Assert.Equal(100 + 2000 + 900, SorAms.Of(Events, Person("A", ("333", 100, 80), ("333bf", null, 900)), max));
        Assert.Equal(5000 + 4000 + 1 + 2000 + 3000 + 1, SorAms.Of(Events, Person("N"), max));
    }

    [Fact]
    public void Events_outside_the_season_list_are_ignored()
    {
        var max = new MaxRankings(
            new Dictionary<string, int> { ["333"] = 10 },
            new Dictionary<string, int> { ["333"] = 10 });

        Assert.Equal(7, SorAms.Of(["333"], Person("A", ("333", 7, 5), ("clock", 1, 1)), max));
    }
}
