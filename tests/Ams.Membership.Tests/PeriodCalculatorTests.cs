using Ams.Membership.Domain;

namespace Ams.Membership.Tests;

public class PeriodCalculatorTests
{
    /// <summary>Instant of a Madrid wall-clock time (tests avoid DST edge hours unless they are the point).</summary>
    private static DateTimeOffset Madrid(int y, int m, int d, int h = 0, int min = 0) =>
        MadridTime.ToInstant(new DateTime(y, m, d, h, min, 0, DateTimeKind.Unspecified));

    [Fact]
    public void A_period_is_twelve_months_on_the_madrid_calendar()
    {
        var start = Madrid(2026, 3, 15, 10);
        Assert.Equal(Madrid(2027, 3, 15, 10), PeriodCalculator.EndOfPeriod(start));
    }

    [Fact]
    public void Wall_clock_is_kept_across_daylight_saving()
    {
        // Starts in summer time (UTC+2), ends in winter time (UTC+1): 10:00 local both times.
        var start = Madrid(2026, 7, 1, 10);
        var end = PeriodCalculator.EndOfPeriod(start);
        Assert.Equal(new DateTimeOffset(2027, 7, 1, 8, 0, 0, TimeSpan.Zero), end);

        var winterStart = Madrid(2026, 12, 1, 10);
        Assert.Equal(new DateTimeOffset(2027, 12, 1, 9, 0, 0, TimeSpan.Zero), PeriodCalculator.EndOfPeriod(winterStart));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), winterStart);
    }

    [Fact]
    public void Period_started_on_29_february_ends_on_28_february()
    {
        var start = Madrid(2028, 2, 29, 12);
        Assert.Equal(Madrid(2029, 2, 28, 12), PeriodCalculator.EndOfPeriod(start));
    }

    [Fact]
    public void Period_started_on_28_february_before_a_leap_year_ends_on_28_february()
    {
        Assert.Equal(Madrid(2028, 2, 28), PeriodCalculator.EndOfPeriod(Madrid(2027, 2, 28)));
    }

    [Fact]
    public void Period_ending_in_a_leap_year_from_1_march_ends_on_1_march()
    {
        Assert.Equal(Madrid(2029, 3, 1), PeriodCalculator.EndOfPeriod(Madrid(2028, 3, 1)));
    }

    [Fact]
    public void Chains_anchored_on_the_first_start_do_not_drift_after_a_29_february()
    {
        var anchor = Madrid(2028, 2, 29, 12);
        Assert.Equal(Madrid(2029, 2, 28, 12), PeriodCalculator.EndOfPeriod(anchor, 1));
        Assert.Equal(Madrid(2030, 2, 28, 12), PeriodCalculator.EndOfPeriod(anchor, 2));
        Assert.Equal(Madrid(2032, 2, 29, 12), PeriodCalculator.EndOfPeriod(anchor, 4));
    }

    [Fact]
    public void Years_must_be_positive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PeriodCalculator.EndOfPeriod(Madrid(2026, 1, 1), 0));

    [Fact]
    public void Paid_invoice_opens_a_period_from_the_invoice_period_start()
    {
        var invoiceStart = Madrid(2026, 11, 19, 9, 30);
        var period = PeriodCalculator.ForPaidInvoice(invoiceStart);
        Assert.Equal(invoiceStart, period.StartsAt);
        Assert.Equal(Madrid(2027, 11, 19, 9, 30), period.EndsAt);
    }

    [Fact]
    public void Manual_grant_starts_at_madrid_midnight_of_the_chosen_date()
    {
        var period = PeriodCalculator.ForManualGrant(new DateOnly(2026, 3, 1));
        Assert.Equal(new DateTimeOffset(2026, 2, 28, 23, 0, 0, TimeSpan.Zero), period.StartsAt); // winter: UTC+1
        Assert.Equal(new DateTimeOffset(2027, 2, 28, 23, 0, 0, TimeSpan.Zero), period.EndsAt);

        var summer = PeriodCalculator.ForManualGrant(new DateOnly(2026, 7, 1));
        Assert.Equal(new DateTimeOffset(2026, 6, 30, 22, 0, 0, TimeSpan.Zero), summer.StartsAt); // summer: UTC+2
    }

    [Fact]
    public void Nonexistent_local_time_in_the_spring_gap_moves_forward_an_hour()
    {
        // 2026-03-29 02:30 does not exist in Madrid (02:00 jumps to 03:00).
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero), MadridTime.ToInstant(new DateTime(2026, 3, 29, 2, 30, 0)));
    }

    [Fact]
    public void Ambiguous_local_time_in_the_autumn_change_takes_the_first_occurrence()
    {
        // 2026-10-25 02:30 happens twice; first is summer time (UTC+2) = 00:30 UTC.
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), MadridTime.ToInstant(new DateTime(2026, 10, 25, 2, 30, 0)));
    }

    [Fact]
    public void Renewal_starts_where_the_paid_time_ends_when_renewing_early()
    {
        var existing = new[] { new PeriodSpan(Madrid(2026, 3, 1), Madrid(2027, 3, 1)) };
        Assert.Equal(Madrid(2027, 3, 1), PeriodCalculator.RenewalStart(existing, Madrid(2027, 1, 10)));
    }

    [Fact]
    public void Renewal_after_a_lapse_starts_at_the_requested_instant()
    {
        var existing = new[] { new PeriodSpan(Madrid(2026, 3, 1), Madrid(2027, 3, 1)) };
        Assert.Equal(Madrid(2027, 6, 1), PeriodCalculator.RenewalStart(existing, Madrid(2027, 6, 1)));
        Assert.Equal(Madrid(2027, 6, 1), PeriodCalculator.RenewalStart([], Madrid(2027, 6, 1)));
    }

    [Fact]
    public void Invitation_trial_end_is_the_end_of_the_current_period()
    {
        var current = new PeriodSpan(Madrid(2026, 3, 1), Madrid(2027, 3, 1));
        Assert.Equal(current.EndsAt, PeriodCalculator.InvitationTrialEnd(current));
    }

    [Theory]
    [InlineData(2027, 1, 30, 30)]
    [InlineData(2027, 2, 28, 1)]
    [InlineData(2027, 3, 1, 0)]
    [InlineData(2027, 3, 2, -1)]
    public void Days_left_counts_madrid_calendar_days(int y, int m, int d, int expected)
    {
        var period = new PeriodSpan(Madrid(2026, 3, 1), Madrid(2027, 3, 1));
        Assert.Equal(expected, PeriodCalculator.DaysLeft(period, new DateOnly(y, m, d)));
    }

    [Fact]
    public void Madrid_date_of_an_instant_near_midnight_uses_the_local_calendar()
    {
        Assert.Equal(new DateOnly(2026, 7, 2), MadridTime.DateOf(new DateTimeOffset(2026, 7, 1, 22, 30, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 1, 1), MadridTime.DateOf(new DateTimeOffset(2026, 1, 1, 22, 30, 0, TimeSpan.Zero)));
    }
}
