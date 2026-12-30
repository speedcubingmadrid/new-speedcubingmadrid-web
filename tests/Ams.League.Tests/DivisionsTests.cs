using Ams.League.Domain;
using Candidate = Ams.League.Domain.Divisions.Candidate;

namespace Ams.League.Tests;

public class DivisionsTests
{
    private static IEnumerable<Candidate> New(int count, string prefix = "n", long sorAmsBase = 0) =>
        Enumerable.Range(1, count).Select(i => new Candidate($"{prefix}{i:000}", sorAmsBase + i));

    private static int[] Sizes(IReadOnlyDictionary<string, int> divisions) =>
        divisions.Values.GroupBy(d => d).OrderBy(g => g.Key).Select(g => g.Count()).ToArray();

    [Theory]
    [InlineData(10, 5, true)]
    [InlineData(10, 9, true)]
    [InlineData(10, 4, false)]
    [InlineData(10, 10, false)]
    [InlineData(7, 4, true)] // half of 7 rounded up
    [InlineData(7, 3, false)]
    public void Max_points_must_be_between_half_of_n_and_n_minus_one(int n, int x, bool valid)
    {
        Assert.Equal(valid, Divisions.Validate(n, x, 15).Count == 0);
    }

    [Fact]
    public void Other_board_values_are_checked()
    {
        Assert.Equal(["max_per_division_too_small"], Divisions.Validate(1, 1, 15));
        Assert.Equal(["family_max_points_invalid"], Divisions.Validate(10, 6, 0));
        Assert.False(Divisions.FamilyHeld(2));
        Assert.True(Divisions.FamilyHeld(3));
    }

    [Theory]
    [InlineData(25, new[] { 10, 15 })] // 5 left (< X = 6): they join the last division
    [InlineData(26, new[] { 10, 10, 6 })]
    [InlineData(5, new[] { 5 })]
    [InlineData(30, new[] { 10, 10, 10 })]
    public void First_season_fills_divisions_of_n_by_sor_ams(int people, int[] sizes)
    {
        var result = Divisions.BySorAms(New(people), maxPerDivision: 10, maxPoints: 6);

        Assert.Equal(sizes, Sizes(result));
        Assert.Equal(1, result["n001"]);
        Assert.Equal(sizes.Length, result[$"n{people:000}"]);
    }

    [Fact]
    public void Returning_people_keep_their_division_and_newcomers_go_where_their_sor_ams_fits()
    {
        var returning = new[]
        {
            new Candidate("r1", 100, 1), new Candidate("r2", 500, 1),
            new Candidate("r3", 50, 2), new Candidate("r4", 900, 2),
        };
        var newcomers = new[] { new Candidate("good", 400), new Candidate("mid", 700), new Candidate("bad", 5000) };

        var result = Divisions.Continue([.. returning, .. newcomers], maxPerDivision: 10, maxPoints: 5);

        Assert.Equal(2, result["r3"]); // kept despite the best SOR AMS: the league result decides
        Assert.Equal(1, result["good"]); // 400 < worst of division 1 (500)
        Assert.Equal(2, result["mid"]); // 700 < worst of division 2 (900)
        Assert.Equal(2, result["bad"]); // worse than everyone: last division
    }

    [Fact]
    public void Continue_never_makes_new_divisions_the_close_already_did()
    {
        var returning = Enumerable.Range(1, 10).Select(i => new Candidate($"a{i:00}", i, 1));
        var last = Enumerable.Range(1, 24).Select(i => new Candidate($"b{i:00}", 100 + i, 2));

        var result = Divisions.Continue([.. returning, .. last, .. New(5, "z", 9000)], maxPerDivision: 10, maxPoints: 5);

        Assert.Equal([10, 29], Sizes(result)); // the last division has no maximum during the season
    }

    [Fact]
    public void Divisions_nobody_returned_to_are_closed_up()
    {
        var result = Divisions.Continue([new Candidate("a", 1, 1), new Candidate("c", 3, 3)], maxPerDivision: 10, maxPoints: 5);

        Assert.Equal((1, 2), (result["a"], result["c"]));
    }

    [Fact]
    public void Without_returning_people_it_is_the_first_season_rule()
    {
        Assert.Equal([10, 10, 6], Sizes(Divisions.Continue(New(26), maxPerDivision: 10, maxPoints: 6)));
    }

    [Fact]
    public void Reglamento_example_pepe_returns_to_his_resulting_division_ignoring_sor_ams()
    {
        var current = new[] { new SeasonParticipant("a", 1, 500), new SeasonParticipant("b", 2, 900), new SeasonParticipant("c", 3, 2000) };

        // Pepe ended a past season relegated to division 2; his SOR AMS would fit division 1.
        Assert.Equal(2, Divisions.PlaceMidSeason(sorAms: 10, previousDivision: 2, current));
        Assert.Equal(3, Divisions.PlaceMidSeason(sorAms: 10, previousDivision: 7, current)); // capped at the last division
    }

    [Fact]
    public void Mid_season_newcomers_go_to_the_first_division_whose_last_is_worse()
    {
        var current = new[] { new SeasonParticipant("a", 1, 500), new SeasonParticipant("b", 2, 900), new SeasonParticipant("c", 2, 700) };

        Assert.Equal(1, Divisions.PlaceMidSeason(499, null, current));
        Assert.Equal(2, Divisions.PlaceMidSeason(500, null, current)); // not better than division 1's last
        Assert.Equal(2, Divisions.PlaceMidSeason(99999, null, current));
        Assert.Equal(1, Divisions.PlaceMidSeason(1, null, []));
    }
}
