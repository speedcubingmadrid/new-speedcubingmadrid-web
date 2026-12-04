using Ams.Membership.Domain;

namespace Ams.Membership.Tests;

public class RenewalReminderPlannerTests
{
    private static DateTimeOffset Madrid(int y, int m, int d, int h = 0) =>
        MadridTime.ToInstant(new DateTime(y, m, d, h, 0, 0, DateTimeKind.Unspecified));

    private static readonly PeriodSpan Year = new(Madrid(2026, 3, 1), Madrid(2027, 3, 1));

    private static MembershipFacts Facts(SubscriptionFacts? sub, params PeriodSpan[] periods) => new(periods.Length == 0 ? [Year] : periods, sub, null);

    private static readonly SubscriptionFacts Auto = new("active", false);

    // ---- 30-day renewal notice ----

    [Fact]
    public void Not_due_31_days_before_the_end() =>
        Assert.Null(RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, Madrid(2027, 1, 29, 4)));

    [Fact]
    public void Due_on_the_day_30_days_before_the_end_and_charges_automatically()
    {
        var reminder = RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, Madrid(2027, 1, 30, 4));
        Assert.NotNull(reminder);
        Assert.Equal(RenewalNoticeKind.AutoCharge, reminder.Kind);
        Assert.Equal(Year.EndsAt, reminder.PeriodEndsAt);
    }

    [Fact]
    public void Still_due_on_later_days_if_the_job_missed_a_run() =>
        Assert.NotNull(RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, Madrid(2027, 2, 20, 4)));

    [Fact]
    public void Due_on_the_last_day_but_not_after_the_period_ended()
    {
        Assert.NotNull(RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, Madrid(2027, 2, 28, 23)));
        Assert.Null(RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, Madrid(2027, 3, 1, 0)));
    }

    [Fact]
    public void Not_sent_twice() =>
        Assert.Null(RenewalReminderPlanner.PlanRenewal(Facts(Auto), true, Madrid(2027, 2, 1, 4)));

    [Theory]
    [InlineData(true, "active")]
    [InlineData(false, "canceled")]
    public void Cancellation_scheduled_or_stopped_gets_an_invitation_instead(bool cancelAtPeriodEnd, string status)
    {
        var reminder = RenewalReminderPlanner.PlanRenewal(Facts(new SubscriptionFacts(status, cancelAtPeriodEnd)), false, Madrid(2027, 2, 1, 4));
        Assert.Equal(RenewalNoticeKind.Invitation, reminder!.Kind);
    }

    [Fact]
    public void Manual_membership_without_subscription_gets_an_invitation()
    {
        var reminder = RenewalReminderPlanner.PlanRenewal(Facts(null), false, Madrid(2027, 2, 1, 4));
        Assert.Equal(RenewalNoticeKind.Invitation, reminder!.Kind);
    }

    [Fact]
    public void Renewal_already_paid_in_advance_gets_nothing()
    {
        var next = new PeriodSpan(Year.EndsAt, Year.EndsAt.AddYears(1));
        Assert.Null(RenewalReminderPlanner.PlanRenewal(Facts(null, Year, next), false, Madrid(2027, 2, 1, 4)));
    }

    [Fact]
    public void Failing_payment_gets_no_notice_because_the_failure_email_covers_it() =>
        Assert.Null(RenewalReminderPlanner.PlanRenewal(Facts(new SubscriptionFacts("past_due", false)), false, Madrid(2027, 2, 1, 4)));

    [Fact]
    public void Non_members_get_no_renewal_notice()
    {
        Assert.Null(RenewalReminderPlanner.PlanRenewal(new MembershipFacts([], null, null), false, Madrid(2027, 2, 1, 4)));
        Assert.Null(RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, Madrid(2026, 2, 1, 4)));
    }

    [Fact]
    public void Day_boundary_uses_the_madrid_calendar()
    {
        // 2027-01-29 23:30 UTC is already 2027-01-30 00:30 in Madrid: day 30 before 1 March.
        Assert.NotNull(RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, new DateTimeOffset(2027, 1, 29, 23, 30, 0, TimeSpan.Zero)));
        Assert.Null(RenewalReminderPlanner.PlanRenewal(Facts(Auto), false, new DateTimeOffset(2027, 1, 29, 22, 30, 0, TimeSpan.Zero)));
    }

    // ---- abandoned checkout ----

    private static readonly DateTimeOffset Started = new(2026, 11, 19, 10, 0, 0, TimeSpan.Zero);

    private static CheckoutAttempt Attempt(DateTimeOffset? sent24 = null, DateTimeOffset? sent7 = null) => new(Started, sent24, sent7);

    private static AbandonedCheckoutReminder? Plan(CheckoutAttempt attempt, TimeSpan after, bool member = false) =>
        RenewalReminderPlanner.PlanAbandonedCheckout(attempt, member, Started + after);

    [Theory]
    [InlineData(0)]
    [InlineData(23)]
    public void Nothing_before_24_hours(int hours) => Assert.Null(Plan(Attempt(), TimeSpan.FromHours(hours)));

    [Fact]
    public void First_reminder_at_24_hours_and_until_the_seventh_day()
    {
        Assert.Equal(AbandonedCheckoutReminder.After24Hours, Plan(Attempt(), TimeSpan.FromHours(24)));
        Assert.Equal(AbandonedCheckoutReminder.After24Hours, Plan(Attempt(), TimeSpan.FromDays(6.9)));
    }

    [Fact]
    public void First_reminder_is_not_repeated() =>
        Assert.Null(Plan(Attempt(sent24: Started.AddDays(1)), TimeSpan.FromDays(3)));

    [Fact]
    public void Second_reminder_at_7_days()
    {
        Assert.Equal(AbandonedCheckoutReminder.After7Days, Plan(Attempt(sent24: Started.AddDays(1)), TimeSpan.FromDays(7)));
        Assert.Equal(AbandonedCheckoutReminder.After7Days, Plan(Attempt(), TimeSpan.FromDays(8)));
    }

    [Fact]
    public void Nothing_after_the_second_one_and_no_more_reminders()
    {
        Assert.Null(Plan(Attempt(sent24: Started.AddDays(1), sent7: Started.AddDays(7)), TimeSpan.FromDays(8)));
        Assert.Null(Plan(Attempt(sent7: Started.AddDays(7)), TimeSpan.FromDays(30)));
    }

    [Fact]
    public void A_reminder_missed_by_more_than_a_week_is_dropped() =>
        Assert.Null(Plan(Attempt(), TimeSpan.FromDays(14)));

    [Fact]
    public void When_the_job_was_late_for_both_only_the_seven_day_reminder_is_sent() =>
        Assert.Equal(AbandonedCheckoutReminder.After7Days, Plan(Attempt(), TimeSpan.FromDays(7.5)));

    [Fact]
    public void People_who_became_members_get_nothing() =>
        Assert.Null(Plan(Attempt(), TimeSpan.FromDays(2), member: true));
}
