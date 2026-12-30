using Ams.League.Domain;

namespace Ams.League.Tests;

public class EligibilityTests
{
    // Competition starting on 2026-05-10 (Madrid, CEST): first day 00:00 local.
    private static readonly DateTimeOffset FirstDay = new(2026, 5, 10, 0, 0, 0, TimeSpan.FromHours(2));

    private static MembershipSpan Span(DateTimeOffset start, DateTimeOffset end) => new(start, end);

    [Fact]
    public void Member_since_before_the_first_day_counts()
    {
        Assert.True(Eligibility.WasMemberAt([Span(FirstDay.AddDays(-30), FirstDay.AddDays(335))], FirstDay));
    }

    [Fact]
    public void Joining_on_the_first_day_does_not_count()
    {
        Assert.False(Eligibility.WasMemberAt([Span(FirstDay.AddHours(9), FirstDay.AddYears(1))], FirstDay));
        Assert.False(Eligibility.WasMemberAt([Span(FirstDay, FirstDay.AddYears(1))], FirstDay));
    }

    [Fact]
    public void Joining_the_day_before_counts()
    {
        Assert.True(Eligibility.WasMemberAt([Span(FirstDay.AddHours(-1), FirstDay.AddYears(1))], FirstDay));
    }

    [Fact]
    public void Expired_before_the_competition_does_not_count()
    {
        Assert.False(Eligibility.WasMemberAt([Span(FirstDay.AddYears(-1), FirstDay.AddDays(-5))], FirstDay));
    }

    [Fact]
    public void Expiring_during_the_competition_counts()
    {
        Assert.True(Eligibility.WasMemberAt([Span(FirstDay.AddYears(-1), FirstDay.AddHours(15))], FirstDay));
    }

    [Fact]
    public void A_gap_of_48_hours_or_less_is_ignored()
    {
        var periods = new[] { Span(FirstDay.AddYears(-1), FirstDay.AddHours(-10)), Span(FirstDay.AddHours(38), FirstDay.AddYears(1)) };

        Assert.True(Eligibility.WasMemberAt(periods, FirstDay));
    }

    [Fact]
    public void A_gap_longer_than_48_hours_excludes_the_competitions_inside_it()
    {
        var periods = new[] { Span(FirstDay.AddYears(-1), FirstDay.AddHours(-10)), Span(FirstDay.AddHours(39), FirstDay.AddYears(1)) };

        Assert.False(Eligibility.WasMemberAt(periods, FirstDay));
        Assert.True(Eligibility.WasMemberAt(periods, FirstDay.AddDays(7)));
        Assert.True(Eligibility.WasMemberAt(periods, FirstDay.AddDays(-7)));
    }

    [Fact]
    public void Merge_joins_overlapping_and_short_gaps_only()
    {
        var t = FirstDay;
        var merged = Eligibility.Merge([
            Span(t.AddDays(10), t.AddDays(20)),
            Span(t, t.AddDays(5)),
            Span(t.AddDays(4), t.AddDays(8)),
            Span(t.AddDays(30), t.AddDays(40)),
        ]);

        Assert.Equal([Span(t, t.AddDays(20)), Span(t.AddDays(30), t.AddDays(40))], merged);
    }
}
