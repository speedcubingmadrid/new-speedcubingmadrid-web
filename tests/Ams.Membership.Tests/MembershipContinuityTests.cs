using Ams.Identity.Contracts;
using Ams.Membership.Domain;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Membership.Tests;

public class MembershipContinuityTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static PeriodSpan Year(DateTimeOffset start) => new(start, start.AddYears(1));

    [Fact]
    public void Touching_periods_merge()
    {
        var first = Year(T0);
        var merged = MembershipContinuity.Merge([Year(first.EndsAt), first]);
        var single = Assert.Single(merged);
        Assert.Equal(new PeriodSpan(T0, T0.AddYears(2)), single);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(47)]
    [InlineData(48)]
    public void Gap_of_48_hours_or_less_is_ignored(int gapHours)
    {
        var first = Year(T0);
        var second = Year(first.EndsAt.AddHours(gapHours));
        var merged = MembershipContinuity.Merge([first, second]);
        Assert.Single(merged);
        Assert.Equal(second.EndsAt, merged[0].EndsAt);
    }

    [Fact]
    public void Gap_over_48_hours_is_a_real_lapse()
    {
        var first = Year(T0);
        var second = Year(first.EndsAt.AddHours(48).AddMinutes(1));
        var merged = MembershipContinuity.Merge([first, second]);
        Assert.Equal(2, merged.Count);
        Assert.Equal(first, merged[0]);
        Assert.Equal(second, merged[1]);
    }

    [Fact]
    public void Ignored_gap_counts_as_member_but_a_real_lapse_does_not()
    {
        var first = Year(T0);
        var shortGap = Year(first.EndsAt.AddHours(30));
        var inGap = first.EndsAt.AddHours(10);
        Assert.True(MembershipContinuity.WasMemberAt([first, shortGap], inGap));

        var longGap = Year(first.EndsAt.AddDays(10));
        Assert.False(MembershipContinuity.WasMemberAt([first, longGap], first.EndsAt.AddDays(5)));
        Assert.True(MembershipContinuity.WasMemberAt([first, longGap], longGap.StartsAt));
        Assert.False(MembershipContinuity.WasMemberAt([first], first.EndsAt));
    }

    [Fact]
    public void Overlapping_and_nested_periods_merge_without_shrinking()
    {
        var outer = new PeriodSpan(T0, T0.AddYears(2));
        var nested = new PeriodSpan(T0.AddMonths(2), T0.AddMonths(5));
        var merged = MembershipContinuity.Merge([nested, outer]);
        Assert.Equal(outer, Assert.Single(merged));
    }

    [Fact]
    public void Continuous_since_is_the_start_of_the_run_that_contains_the_instant()
    {
        var first = Year(T0);
        var second = Year(first.EndsAt.AddHours(40));
        var later = Year(second.EndsAt.AddDays(60));
        Assert.Equal(T0, MembershipContinuity.ContinuousSince([later, second, first], second.StartsAt.AddDays(10)));
        Assert.Equal(later.StartsAt, MembershipContinuity.ContinuousSince([later, second, first], later.StartsAt.AddDays(1)));
        Assert.Null(MembershipContinuity.ContinuousSince([first], first.EndsAt.AddDays(1)));
    }

    [Fact]
    public void Empty_input_is_empty() => Assert.Empty(MembershipContinuity.Merge([]));
}

public class NotificationRecipientsTests
{
    private static AccountAge Age(DateOnly birth, DateTimeOffset now) => AgeRules.Describe(birth, new FakeTimeProvider(now));

    private static readonly DateTimeOffset Now = new(2026, 11, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Adults_get_their_own_mail() =>
        Assert.Equal(NotificationRecipients.Member, NotificationRecipientsRule.For(Age(new DateOnly(2008, 11, 19), Now), hasOwnAccess: true));

    [Fact]
    public void Minors_under_14_only_reach_the_guardian_even_with_an_account() =>
        Assert.Equal(NotificationRecipients.Guardian, NotificationRecipientsRule.For(Age(new DateOnly(2012, 11, 20), Now), hasOwnAccess: true));

    [Fact]
    public void From_14_with_own_access_the_member_also_gets_a_copy()
    {
        var age14 = Age(new DateOnly(2012, 11, 19), Now);
        Assert.Equal(14, age14.Age);
        Assert.Equal(NotificationRecipients.Guardian | NotificationRecipients.Member, NotificationRecipientsRule.For(age14, hasOwnAccess: true));
        Assert.Equal(NotificationRecipients.Guardian, NotificationRecipientsRule.For(age14, hasOwnAccess: false));
    }

    [Fact]
    public void The_day_before_the_eighteenth_birthday_is_still_a_minor_the_day_of_it_is_not()
    {
        Assert.Equal(NotificationRecipients.Guardian | NotificationRecipients.Member, NotificationRecipientsRule.For(Age(new DateOnly(2008, 11, 20), Now), true));
        Assert.Equal(NotificationRecipients.Member, NotificationRecipientsRule.For(Age(new DateOnly(2008, 11, 19), Now), true));
    }
}
