using Ams.Membership.Domain;

namespace Ams.Membership.Tests;

public class MembershipStateCalculatorTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddYears(1);

    private static PeriodSpan Year() => new(Start, End);

    private static MembershipFacts Facts(PeriodSpan[]? periods = null, SubscriptionFacts? sub = null, DateTimeOffset? checkout = null) =>
        new(periods ?? [], sub, checkout);

    private static SubscriptionFacts Active(bool cancelAtPeriodEnd = false) => new("active", cancelAtPeriodEnd);

    private static MembershipState At(MembershipFacts facts, DateTimeOffset now) => MembershipStateCalculator.Calculate(facts, now);

    [Fact]
    public void Nothing_at_all_is_registered() =>
        Assert.Equal(MembershipState.Registered, At(Facts(), Start));

    [Fact]
    public void Open_checkout_without_periods_is_payment_started()
    {
        var now = Start;
        Assert.Equal(MembershipState.PaymentStarted, At(Facts(checkout: now.AddHours(1)), now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Expired_checkout_is_back_to_registered(int minutesFromNow)
    {
        var now = Start;
        Assert.Equal(MembershipState.Registered, At(Facts(checkout: now.AddMinutes(minutesFromNow)), now));
    }

    [Fact]
    public void Paid_period_with_active_subscription_is_member()
    {
        var facts = Facts([Year()], Active());
        Assert.Equal(MembershipState.Member, At(facts, Start));
        Assert.Equal(MembershipState.Member, At(facts, End.AddTicks(-1)));
    }

    [Fact]
    public void Manual_membership_without_subscription_is_member()
    {
        Assert.Equal(MembershipState.Member, At(Facts([Year()]), Start.AddMonths(6)));
    }

    [Fact]
    public void Trialing_subscription_inside_a_period_is_member() =>
        Assert.Equal(MembershipState.Member, At(Facts([Year()], new SubscriptionFacts("trialing", false)), Start.AddMonths(6)));

    [Fact]
    public void Cancel_at_period_end_is_scheduled_cancellation_until_the_end()
    {
        var facts = Facts([Year()], Active(cancelAtPeriodEnd: true));
        Assert.Equal(MembershipState.ScheduledCancellation, At(facts, Start.AddMonths(3)));
        Assert.Equal(MembershipState.ScheduledCancellation, At(facts, End.AddTicks(-1)));
        Assert.Equal(MembershipState.Expired, At(facts, End));
    }

    [Fact]
    public void Cancelled_subscription_with_time_left_is_scheduled_cancellation() =>
        Assert.Equal(MembershipState.ScheduledCancellation, At(Facts([Year()], new SubscriptionFacts("canceled", false)), Start.AddMonths(3)));

    [Theory]
    [InlineData("past_due")]
    [InlineData("unpaid")]
    public void Failing_subscription_inside_the_period_is_payment_pending(string status) =>
        Assert.Equal(MembershipState.PaymentPending, At(Facts([Year()], new SubscriptionFacts(status, false)), Start.AddMonths(3)));

    [Fact]
    public void Failing_beats_scheduled_cancellation()
    {
        var facts = Facts([Year()], new SubscriptionFacts("past_due", true));
        Assert.Equal(MembershipState.PaymentPending, At(facts, Start.AddMonths(1)));
    }

    [Fact]
    public void Failed_renewal_keeps_the_member_pending_until_stripe_cancels()
    {
        var facts = Facts([Year()], new SubscriptionFacts("past_due", false));
        Assert.Equal(MembershipState.PaymentPending, At(facts, End.AddHours(1)));
        Assert.Equal(MembershipState.PaymentPending, At(facts, End.AddDays(21)));
        Assert.Equal(MembershipState.PaymentPending, At(facts, End.AddDays(200))); // no limit of our own: the Stripe dashboard decides
        Assert.Equal(MembershipState.Expired, At(Facts([Year()], new SubscriptionFacts("canceled", false)), End.AddDays(21)));
        Assert.Equal(MembershipState.Expired, At(Facts([Year()], new SubscriptionFacts("unpaid", false)), End.AddDays(21))); // the other way Stripe gives up
    }

    [Theory]
    [InlineData("active")]
    [InlineData("trialing")]
    public void A_subscription_about_to_renew_keeps_its_member_while_the_charge_arrives(string status)
    {
        var facts = Facts([Year()], new SubscriptionFacts(status, false));
        Assert.Equal(MembershipState.Member, At(facts, End));
        Assert.Equal(MembershipState.Member, At(facts, End.AddHours(2)));
    }

    [Fact]
    public void Stripe_giving_up_ends_the_period_at_its_original_date()
    {
        var facts = Facts([Year()], new SubscriptionFacts("canceled", false));
        Assert.Equal(MembershipState.Expired, At(facts, End.AddHours(1)));
    }

    [Fact]
    public void Ended_period_without_renewal_is_expired_even_with_an_open_checkout()
    {
        var facts = Facts([Year()], new SubscriptionFacts("canceled", false), checkout: End.AddDays(2));
        Assert.Equal(MembershipState.Expired, At(facts, End.AddDays(1)));
    }

    [Fact]
    public void Renewal_period_keeps_the_member_without_a_gap()
    {
        var second = new PeriodSpan(End, End.AddYears(1));
        var facts = Facts([Year(), second], Active());
        Assert.Equal(MembershipState.Member, At(facts, End));
        Assert.Equal(MembershipState.Member, At(facts, End.AddTicks(-1)));
    }

    [Fact]
    public void Lapse_between_periods_is_expired_then_member_again()
    {
        var returnStart = End.AddMonths(3);
        var facts = Facts([Year(), new PeriodSpan(returnStart, returnStart.AddYears(1))]); // manual memberships: no subscription
        Assert.Equal(MembershipState.Expired, At(facts, End.AddMonths(1)));
        Assert.Equal(MembershipState.Member, At(facts, returnStart));
    }

    [Fact]
    public void Future_only_period_is_not_membership_yet()
    {
        var facts = Facts([Year()], null, checkout: null);
        Assert.Equal(MembershipState.Registered, At(facts, Start.AddDays(-1)));
        Assert.Equal(MembershipState.PaymentStarted, At(Facts([Year()], null, Start.AddHours(5)), Start.AddDays(-1)));
    }

    [Theory]
    [InlineData("Member", true)]
    [InlineData("ScheduledCancellation", true)]
    [InlineData("PaymentPending", true)]
    [InlineData("Registered", false)]
    [InlineData("PaymentStarted", false)]
    [InlineData("Expired", false)]
    public void Only_member_states_count_as_members(string state, bool expected) =>
        Assert.Equal(expected, Enum.Parse<MembershipState>(state).IsMember());

    [Fact]
    public void Is_member_helper_matches_the_state()
    {
        Assert.True(MembershipStateCalculator.IsMember(Facts([Year()], Active(true)), Start.AddDays(10)));
        Assert.False(MembershipStateCalculator.IsMember(Facts([Year()], Active(true)), End));
    }
}
