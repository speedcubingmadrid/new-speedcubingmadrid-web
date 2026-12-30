using Ams.League.Domain;

namespace Ams.League.Tests;

public class StandingsTests
{
    private static List<SeasonParticipant> Division(int division, int count, string prefix, long sorAmsBase = 0) =>
        Enumerable.Range(1, count).Select(i => new SeasonParticipant($"{prefix}{i:00}", division, sorAmsBase + i)).ToList();

    // Points that put everyone of a division in the listed order (first = most points).
    private static Dictionary<string, int> Descending(IEnumerable<SeasonParticipant> people) =>
        people.Select((p, i) => (p.WcaId, Points: 1000 - i)).ToDictionary(x => x.WcaId, x => x.Points);

    [Fact]
    public void Equal_points_share_the_rank_and_the_season_sor_ams_orders_the_table()
    {
        var people = new[] { new SeasonParticipant("A", 1, 300), new SeasonParticipant("B", 1, 100), new SeasonParticipant("C", 1, 200) };
        var points = new Dictionary<string, int> { ["A"] = 10, ["B"] = 10 };

        var table = Standings.Compute(Track.Standard, people, points, maxPerDivision: 10, maxPoints: 5);

        Assert.Equal(["B", "A", "C"], table.Select(s => s.WcaId));
        Assert.Equal([1, 1, 3], table.Select(s => s.Rank));
        Assert.Equal([true, true, false], table.Select(s => s.Tied));
        Assert.Equal(0, table[2].Points); // listed with 0 points
    }

    [Fact]
    public void Top_three_go_up_and_relegations_keep_every_division_at_most_n()
    {
        // N = 10; divisions of 10, 12 and 15.
        var d1 = Division(1, 10, "a");
        var d2 = Division(2, 12, "b");
        var d3 = Division(3, 15, "c");
        var points = Descending(d1).Concat(Descending(d2)).Concat(Descending(d3)).ToDictionary();

        var table = Standings.Compute(Track.Standard, [.. d1, .. d2, .. d3], points, maxPerDivision: 10, maxPoints: 5);

        int Count(int division, Movement m) => table.Count(s => s.Division == division && s.Movement == m);
        Assert.Equal((0, 3), (Count(1, Movement.Up), Count(1, Movement.Down)));
        Assert.Equal((3, 5), (Count(2, Movement.Up), Count(2, Movement.Down))); // 12 - 3 up + 3 from d3 + 3 from d1 - 10 = 5
        Assert.Equal((3, 7), (Count(3, Movement.Up), Count(3, Movement.Down))); // the last division splits (below)
        Assert.Equal(["b01", "b02", "b03"], table.Where(s => s.Division == 2 && s.Movement == Movement.Up).Select(s => s.WcaId));
        Assert.Equal(["b08", "b09", "b10", "b11", "b12"], table.Where(s => s.Division == 2 && s.Movement == Movement.Down).Select(s => s.WcaId));

        var next = Standings.ResultingDivisions(table);
        Assert.Equal(10, next.Values.Count(d => d == 1));
        Assert.Equal(10, next.Values.Count(d => d == 2));
        // Division 3 would end with 12 + 5 relegated = 17 > N + X = 15: its 7 with fewest points start division 4.
        Assert.Equal(10, next.Values.Count(d => d == 3));
        Assert.Equal(["c09", "c10", "c11", "c12", "c13", "c14", "c15"], next.Where(kv => kv.Value == 4).Select(kv => kv.Key).Order());
        Assert.All(table.Where(s => s.NextDivision == 4), s => Assert.Equal(Movement.Down, s.Movement));
    }

    [Fact]
    public void The_last_division_is_not_split_up_to_n_plus_x()
    {
        var d1 = Division(1, 10, "a");
        var d2 = Division(2, 15, "b"); // 15 - 3 up + 3 down = 15 = N + X
        var points = Descending(d1).Concat(Descending(d2)).ToDictionary();

        var table = Standings.Compute(Track.Standard, [.. d1, .. d2], points, maxPerDivision: 10, maxPoints: 5);

        Assert.Equal(15, Standings.ResultingDivisions(table).Values.Count(d => d == 2));
        Assert.Equal(0, table.Count(s => s.Division == 2 && s.Movement == Movement.Down));
    }

    [Fact]
    public void The_new_division_takes_who_would_be_relegated_by_points_not_by_sor_ams()
    {
        // Board decision 2026-12-31: whoever scored more stays, even with a worse SOR AMS.
        var d1 = Division(1, 10, "a");
        var d2 = Enumerable.Range(1, 17).Select(i => new SeasonParticipant($"b{i:00}", 2, 1000 - i)).ToList(); // b17 best SOR AMS
        var points = Descending(d1).Concat(Descending(d2)).ToDictionary(); // b01 most points

        var table = Standings.Compute(Track.Standard, [.. d1, .. d2], points, maxPerDivision: 10, maxPoints: 5);
        var next = Standings.ResultingDivisions(table);

        // 17 - 3 up + 3 down from d1 = 17 > 15: keep 10, the 7 with fewest points of division 2 (b11..b17) go to division 3.
        Assert.Equal(["b11", "b12", "b13", "b14", "b15", "b16", "b17"], next.Where(kv => kv.Value == 3).Select(kv => kv.Key).Order());
        // The three relegated from division 1 are protected: they land in division 2 and stay there.
        Assert.All(table.Where(s => s.Division == 1 && s.Movement == Movement.Down), s => Assert.Equal(2, s.NextDivision));
    }

    [Fact]
    public void A_single_overfull_division_is_split_by_points_into_as_many_as_needed()
    {
        var d1 = Division(1, 40, "a");

        var table = Standings.Compute(Track.Standard, d1, Descending(d1), maxPerDivision: 10, maxPoints: 5);
        var next = Standings.ResultingDivisions(table);

        // Keep 10; the other 30 (> 15) fill division 2 with the best 10 of them, and the 20 left (> 15) give 10 + 10.
        Assert.Equal([10, 10, 10, 10], next.Values.GroupBy(d => d).OrderBy(g => g.Key).Select(g => g.Count()));
        Assert.Equal(1, next["a10"]);
        Assert.Equal(2, next["a11"]);
        Assert.Equal(4, next["a40"]);
        Assert.Equal(Movement.Down, table.Single(s => s.WcaId == "a40").Movement);
    }

    [Fact]
    public void Nobody_moves_two_divisions_and_promoted_people_are_never_relegated()
    {
        // Tiny divisions: everyone not promoted from division 2 would be needed to make room.
        var d1 = Division(1, 4, "a");
        var d2 = Division(2, 4, "b");
        var d3 = Division(3, 4, "c");
        var points = Descending(d1).Concat(Descending(d2)).Concat(Descending(d3)).ToDictionary();

        var table = Standings.Compute(Track.Standard, [.. d1, .. d2, .. d3], points, maxPerDivision: 4, maxPoints: 2);

        Assert.Equal(Movement.Up, table.Single(s => s.WcaId == "b01").Movement);
        Assert.Equal(Movement.Down, table.Single(s => s.WcaId == "b04").Movement);
        Assert.Equal(1, table.Count(s => s.Division == 2 && s.Movement == Movement.Down)); // only one was not promoted
        Assert.All(Standings.ResultingDivisions(table), kv => Assert.InRange(kv.Value, 1, 3));
    }

    [Fact]
    public void Promotion_ties_use_the_close_sor_ams()
    {
        var d1 = Division(1, 5, "a");
        var d2 = new List<SeasonParticipant>
        {
            new("b1", 2, 1), new("b2", 2, 2), new("b3", 2, 3), new("b4", 2, 4), new("b5", 2, 5),
        };
        var points = Descending(d1)
            .Concat(new Dictionary<string, int> { ["b1"] = 30, ["b2"] = 20, ["b3"] = 10, ["b4"] = 10, ["b5"] = 0 })
            .ToDictionary();

        var during = Standings.Compute(Track.Standard, [.. d1, .. d2], points, maxPerDivision: 10, maxPoints: 5);
        var atClose = Standings.Compute(Track.Standard, [.. d1, .. d2], points, maxPerDivision: 10, maxPoints: 5,
            promotionTieBreak: new Dictionary<string, long> { ["b3"] = 900, ["b4"] = 800 });

        Assert.Equal(Movement.Up, during.Single(s => s.WcaId == "b3").Movement); // season SOR AMS 3 < 4
        Assert.Equal(Movement.Stay, during.Single(s => s.WcaId == "b4").Movement);
        Assert.Equal(Movement.Stay, atClose.Single(s => s.WcaId == "b3").Movement); // improved PRs: 800 < 900
        Assert.Equal(Movement.Up, atClose.Single(s => s.WcaId == "b4").Movement);
    }

    [Fact]
    public void Relegation_ties_send_the_worse_sor_ams_down_first()
    {
        var d1 = new List<SeasonParticipant>
        {
            new("a1", 1, 1), new("a2", 1, 2), new("a3", 1, 3), new("a4", 1, 40), new("a5", 1, 50),
        };
        var d2 = Division(2, 3, "b");
        var points = new Dictionary<string, int> { ["a1"] = 50, ["a2"] = 40, ["a3"] = 0, ["a4"] = 0, ["a5"] = 30 };

        var table = Standings.Compute(Track.Standard, [.. d1, .. d2], points, maxPerDivision: 10, maxPoints: 5);

        // Three go down: a3 and a4 (0 points) and then... the next lowest is a5 (30).
        Assert.Equal(["a3", "a4", "a5"], table.Where(s => s.Movement == Movement.Down).Select(s => s.WcaId).Order());

        var tight = Standings.Compute(Track.Standard, [.. d1, .. d2],
            new Dictionary<string, int> { ["a1"] = 50, ["a2"] = 40, ["a3"] = 10, ["a4"] = 10, ["a5"] = 10 }, maxPerDivision: 10, maxPoints: 5);
        Assert.Equal(Movement.Down, tight.Single(s => s.WcaId == "a5").Movement);
        Assert.Equal(Movement.Down, tight.Single(s => s.WcaId == "a4").Movement);
        Assert.Equal(Movement.Down, tight.Single(s => s.WcaId == "a3").Movement);

        var tighter = Standings.Compute(Track.Standard, [.. d1, .. d2],
            new Dictionary<string, int> { ["a1"] = 50, ["a2"] = 10, ["a3"] = 10, ["a4"] = 10, ["a5"] = 10 }, maxPerDivision: 10, maxPoints: 5);
        Assert.Equal(Movement.Stay, tighter.Single(s => s.WcaId == "a2").Movement); // best SOR AMS of the four tied
        Assert.All(tighter.Where(s => s.WcaId is "a3" or "a4" or "a5"), s => Assert.Equal(Movement.Down, s.Movement));
    }

    [Fact]
    public void A_single_division_and_familiares_never_move()
    {
        var people = Division(1, 8, "a");

        Assert.All(Standings.Compute(Track.Standard, people, Descending(people), 10, 5), s => Assert.Equal(Movement.Stay, s.Movement));
        var family = Division(1, 8, "f");
        Assert.All(Standings.Compute(Track.Family, family, Descending(family), 3, 2), s => Assert.Equal(Movement.Stay, s.Movement));
    }
}
