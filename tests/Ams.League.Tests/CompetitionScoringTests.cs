using Ams.League.Domain;

namespace Ams.League.Tests;

public class CompetitionScoringTests
{
    private static readonly ScoringRules Bronze = new(["333", "222"], MaxPoints: 5, CompetitionCategory.Bronze);

    private static EventRound Round(string e, int order, params string[] byPosition) =>
        new(e, order, byPosition.Select((id, i) => new RoundResult(id, i + 1)).ToList());

    private static CompetitionScore Of(IEnumerable<CompetitionScore> scores, string id) => scores.Single(s => s.WcaId == id);

    [Fact]
    public void Sor_uses_the_last_round_reached_and_first_round_count_plus_one_when_absent()
    {
        var rounds = new[]
        {
            Round("333", 1, "A", "B", "C", "X1", "X2"),
            Round("333", 2, "B", "A"),
            Round("222", 1, "C", "X1"),
        };

        var scores = CompetitionScoring.Score(Bronze, rounds, [new("A", 1, 10), new("B", 1, 20), new("C", 1, 30)]);

        Assert.Equal(2 + 3, Of(scores, "A").Sor); // 333 final 2nd; 222 absent: 2 + 1
        Assert.Equal(1 + 3, Of(scores, "B").Sor);
        Assert.Equal(3 + 1, Of(scores, "C").Sor); // 333 out in round 1 (3rd); 222 1st
    }

    [Fact]
    public void Events_not_in_the_season_list_are_ignored()
    {
        var rounds = new[] { Round("333", 1, "A", "B"), Round("clock", 1, "B", "A") };

        var scores = CompetitionScoring.Score(Bronze, rounds, [new("A", 1, 10), new("B", 1, 20)]);

        Assert.Equal(1, Of(scores, "A").Sor); // 222 not held: does not add anything
        Assert.Equal(2, Of(scores, "B").Sor);
    }

    [Fact]
    public void Someone_without_results_in_counted_events_does_not_score()
    {
        var rounds = new[] { Round("333", 1, "A"), Round("clock", 1, "B") };

        var scores = CompetitionScoring.Score(Bronze, rounds, [new("A", 1, 10), new("B", 1, 20), new("C", 1, 5)]);

        Assert.Equal(["A"], scores.Select(s => s.WcaId));
    }

    [Fact]
    public void Points_go_by_division_rank_times_the_multiplier_down_to_zero()
    {
        var rules = Bronze with { MaxPoints = 2, Category = CompetitionCategory.Gold };
        var rounds = new[] { Round("333", 1, "A", "B", "C", "D") };

        var scores = CompetitionScoring.Score(rules, rounds, [new("A", 1, 1), new("B", 1, 2), new("C", 1, 3), new("D", 2, 4)]);

        Assert.Equal(6, Of(scores, "A").Points);
        Assert.Equal(3, Of(scores, "B").Points);
        Assert.Equal(0, Of(scores, "C").Points);
        Assert.Equal(6, Of(scores, "D").Points); // first of division 2
    }

    [Fact]
    public void Reglamento_example_overall_and_division_positions_differ()
    {
        // Reglamento 2: X (division 1) is 12th of the members overall but 10th of its division; Y (division 2) is 10th overall
        // and 1st of its division. Each gets the points of their division position.
        var byPosition = Enumerable.Range(1, 9).Select(i => $"D1_{i}").Concat(["Y", "D2_2", "X"]).ToArray();
        var entrants = Enumerable.Range(1, 9).Select(i => new Entrant($"D1_{i}", 1, i))
            .Append(new Entrant("X", 1, 50))
            .Append(new Entrant("Y", 2, 100))
            .Append(new Entrant("D2_2", 2, 200))
            .ToList();

        var scores = CompetitionScoring.Score(Bronze with { Events = ["333"] }, [Round("333", 1, byPosition)], entrants);

        Assert.Equal((12, 10), (Of(scores, "X").OverallPosition, Of(scores, "X").DivisionPosition));
        Assert.Equal((10, 1), (Of(scores, "Y").OverallPosition, Of(scores, "Y").DivisionPosition));
        Assert.Equal(5, Of(scores, "Y").Points);
        Assert.Equal(0, Of(scores, "X").Points);
    }

    [Fact]
    public void Equal_sor_share_the_position_and_the_sor_ams_orders_the_points()
    {
        // A and B: 1 + 2 = 3 each; A has the better (lower) SOR AMS.
        var rounds = new[] { Round("333", 1, "A", "B", "C"), Round("222", 1, "B", "A", "C") };

        var scores = CompetitionScoring.Score(Bronze, rounds, [new("A", 1, 100), new("B", 1, 50), new("C", 1, 1)]);

        var a = Of(scores, "A");
        var b = Of(scores, "B");
        Assert.Equal((1, 1), (a.DivisionPosition, b.DivisionPosition));
        Assert.True(a.Tied && b.Tied);
        Assert.Equal((2, 1), (a.DivisionOrder, b.DivisionOrder));
        Assert.Equal((4, 5), (a.Points, b.Points));
        Assert.Equal((100L, 50L), (a.TieBreakSorAms, b.TieBreakSorAms));
        Assert.False(a.FullTie);
        var c = Of(scores, "C");
        Assert.Equal((3, 3, false, (long?)null), (c.DivisionPosition, c.DivisionOrder, c.Tied, c.TieBreakSorAms));
    }

    [Fact]
    public void A_full_tie_gives_both_the_higher_points_and_skips_the_next_place()
    {
        // Board decision 2026-12-31. X = 6, gold (× 3): A first; B and C equal SOR and equal SOR AMS for 2nd; D after them.
        var rounds = new[] { Round("333", 1, "A", "2020BBBB01", "2019CCCC01", "D"), Round("222", 1, "A", "2019CCCC01", "2020BBBB01", "D") };
        var gold = new ScoringRules(["333", "222"], 6, CompetitionCategory.Gold);

        var scores = CompetitionScoring.Score(gold, rounds, [new("A", 1, 1), new("2020BBBB01", 1, 7), new("2019CCCC01", 1, 7), new("D", 1, 2)]);

        Assert.Equal(["A", "2019CCCC01", "2020BBBB01", "D"], scores.Select(s => s.WcaId));
        Assert.Equal([18, 15, 15, 9], scores.Select(s => s.Points)); // the 12 of 3rd place go to nobody
        Assert.Equal([1, 2, 2, 4], scores.Select(s => s.DivisionPosition));
        Assert.Equal([false, true, true, false], scores.Select(s => s.FullTie));
    }

    [Fact]
    public void Ties_are_per_division()
    {
        var rounds = new[] { Round("333", 1, "A", "B"), Round("222", 1, "B", "A") };

        var scores = CompetitionScoring.Score(Bronze, rounds, [new("A", 1, 1), new("B", 2, 2)]);

        Assert.All(scores, s => Assert.False(s.Tied));
        Assert.All(scores, s => Assert.Equal(1, s.OverallPosition));
        Assert.All(scores, s => Assert.Equal(5, s.Points));
    }
}
