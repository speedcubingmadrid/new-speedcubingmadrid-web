using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;

namespace Ams.Membership.Tests;

public class BillingPlannerTests
{
    private static DateTimeOffset Madrid(int y, int m, int d, int h = 10) =>
        MadridTime.ToInstant(new DateTime(y, m, d, h, 0, 0, DateTimeKind.Unspecified));

    private static PeriodSpan Span(DateTimeOffset start) => new(start, PeriodCalculator.EndOfPeriod(start));

    // ---- period planning ----

    [Fact]
    public void First_paid_invoice_opens_twelve_months_from_the_invoice_period_start()
    {
        var start = Madrid(2026, 11, 20);
        var plan = BillingPlanner.PlanPeriod([], start, "subscription_create");
        Assert.Equal(start, plan.StartsAt);
        Assert.Equal(Madrid(2027, 11, 20), plan.EndsAt);
        Assert.Equal(BillingValues.CauseJoin, plan.Cause);
    }

    [Fact]
    public void Renewal_continues_the_previous_period_without_a_gap()
    {
        var first = Span(Madrid(2026, 11, 20));
        var plan = BillingPlanner.PlanPeriod([first], first.EndsAt, "subscription_cycle");
        Assert.Equal(first.EndsAt, plan.StartsAt);
        Assert.Equal(Madrid(2028, 11, 20), plan.EndsAt);
        Assert.Equal(BillingValues.CauseRenewal, plan.Cause);
    }

    [Fact]
    public void A_payment_inside_paid_time_starts_when_that_time_ends()
    {
        // e.g. an online payment while a manual grant is still running: never overlap.
        var manual = Span(Madrid(2026, 6, 1, 0));
        var plan = BillingPlanner.PlanPeriod([manual], Madrid(2026, 11, 20), "subscription_create");
        Assert.Equal(manual.EndsAt, plan.StartsAt);
        Assert.Equal(BillingValues.CauseRenewal, plan.Cause);
    }

    [Fact]
    public void A_new_subscription_after_a_long_lapse_is_a_join()
    {
        var old = Span(Madrid(2023, 1, 10));
        var plan = BillingPlanner.PlanPeriod([old], Madrid(2026, 11, 20), "subscription_create");
        Assert.Equal(Madrid(2026, 11, 20), plan.StartsAt);
        Assert.Equal(BillingValues.CauseJoin, plan.Cause);
    }

    [Fact]
    public void A_cycle_invoice_is_a_renewal_even_without_earlier_periods()
    {
        Assert.Equal(BillingValues.CauseRenewal, BillingPlanner.PlanPeriod([], Madrid(2026, 11, 20), "subscription_cycle").Cause);
    }

    // ---- refunds ----

    [Theory]
    [InlineData(10, 0, "paid", 0, "paid")]
    [InlineData(10, 4, "paid", 4, "partially_refunded")]
    [InlineData(10, 10, "paid", 10, "refunded")]
    [InlineData(10, 25, "paid", 10, "refunded")]
    [InlineData(10, 0, "partially_refunded", 0, "paid")]
    [InlineData(10, -3, "paid", 0, "paid")]
    public void Refund_status_follows_the_refunded_amount(double gross, double refunded, string current, double expectedRefunded, string expectedStatus)
    {
        var (amount, status) = BillingPlanner.ApplyRefund((decimal)gross, (decimal)refunded, current);
        Assert.Equal((decimal)expectedRefunded, amount);
        Assert.Equal(expectedStatus, status);
    }

    // ---- expiry ----

    private static readonly SubscriptionFacts Active = new("active", false);

    [Fact]
    public void A_period_that_has_not_ended_is_left_alone()
    {
        var p = Span(Madrid(2026, 11, 20));
        Assert.Equal(ExpiryAction.NotYet, BillingPlanner.DecideExpiry(p, [p], Active, Madrid(2027, 1, 1)).Action);
    }

    [Fact]
    public void A_renewed_period_is_just_closed()
    {
        var first = Span(Madrid(2025, 11, 20));
        var second = Span(first.EndsAt);
        Assert.Equal(ExpiryAction.Superseded, BillingPlanner.DecideExpiry(first, [first, second], Active, Madrid(2026, 12, 1)).Action);
    }

    [Fact]
    public void A_successor_starting_within_the_ignorable_gap_still_counts()
    {
        // Stripe renews on UTC anchors, so the renewal can start an hour after the Madrid wall-clock end.
        var first = Span(Madrid(2025, 11, 20));
        var second = Span(first.EndsAt.AddHours(1));
        Assert.Equal(ExpiryAction.Superseded, BillingPlanner.DecideExpiry(first, [first, second], Active, Madrid(2026, 12, 1)).Action);

        var late = Span(first.EndsAt.AddDays(3));
        Assert.Equal(ExpiryAction.Expire, BillingPlanner.DecideExpiry(first, [first, late], Active, Madrid(2027, 12, 1)).Action);
    }

    [Fact]
    public void A_period_without_successor_expires()
    {
        var p = Span(Madrid(2025, 11, 20));
        Assert.Equal(ExpiryAction.KeepForRetry, BillingPlanner.DecideExpiry(p, [p], Active, p.EndsAt.AddHours(1)).Action); // about to renew
        var decision = BillingPlanner.DecideExpiry(p, [p], new SubscriptionFacts("unpaid", false), Madrid(2026, 11, 21));
        Assert.Equal((ExpiryAction.Expire, BillingValues.EndExpired), (decision.Action, decision.Cause));
    }

    [Fact]
    public void Manual_memberships_without_subscription_expire()
    {
        var p = Span(Madrid(2025, 11, 20));
        Assert.Equal(ExpiryAction.Expire, BillingPlanner.DecideExpiry(p, [p], null, Madrid(2026, 11, 21)).Action);
    }

    [Theory]
    [InlineData("canceled", false)]
    [InlineData("active", true)]
    public void A_cancelled_subscription_ends_the_membership_as_cancelled(string status, bool atPeriodEnd)
    {
        var p = Span(Madrid(2025, 11, 20));
        var decision = BillingPlanner.DecideExpiry(p, [p], new SubscriptionFacts(status, atPeriodEnd), Madrid(2026, 11, 21));
        Assert.Equal(BillingValues.EndCancelled, decision.Cause);
    }

    [Fact]
    public void Failing_renewal_keeps_the_period_open_until_stripe_cancels()
    {
        var p = Span(Madrid(2025, 11, 20));
        var failing = new SubscriptionFacts("past_due", false);
        Assert.Equal(ExpiryAction.KeepForRetry, BillingPlanner.DecideExpiry(p, [p], failing, p.EndsAt.AddDays(21)).Action);
        Assert.Equal(ExpiryAction.Expire, BillingPlanner.DecideExpiry(p, [p], new SubscriptionFacts("canceled", false), p.EndsAt.AddDays(21)).Action);
    }

    [Fact]
    public void Only_the_latest_period_is_cancelled_older_gaps_are_expired()
    {
        var old = Span(Madrid(2022, 1, 10));
        var latest = Span(Madrid(2025, 11, 20));
        var canceled = new SubscriptionFacts("canceled", false);
        Assert.Equal(BillingValues.EndExpired, BillingPlanner.DecideExpiry(old, [old, latest], canceled, Madrid(2026, 12, 1)).Cause);
        Assert.Equal(BillingValues.EndCancelled, BillingPlanner.DecideExpiry(latest, [old, latest], canceled, Madrid(2026, 12, 1)).Cause);
    }
}
