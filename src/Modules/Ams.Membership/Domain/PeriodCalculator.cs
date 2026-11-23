namespace Ams.Membership.Domain;

/// <summary>
/// 12-month period arithmetic on the Madrid calendar (M3.3). A period is <c>[start, start + 12 months)</c> where the month
/// addition is done on the Madrid wall clock, so a period started at 10:00 local ends at 10:00 local a year later across
/// daylight saving changes.
/// </summary>
/// <remarks>
/// <b>29 February:</b> a period that starts on 29 February ends on <b>28 February</b> of the following (non-leap) year, the
/// same clamp Stripe applies to yearly billing anchors. Chains of renewals must be computed from the first start with
/// <see cref="EndOfPeriod"/> (<c>years</c> &gt; 1) or taken from the Stripe invoice, never by adding a year to the previous
/// clamped end: from 29 February 2028 the fourth end is 29 February 2032, not 28 February.
/// </remarks>
internal static class PeriodCalculator
{
    public const int PeriodMonths = 12;

    /// <summary>End (exclusive) of the period of <paramref name="years"/> years that starts at <paramref name="startsAt"/>.</summary>
    public static DateTimeOffset EndOfPeriod(DateTimeOffset startsAt, int years = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(years, 1);
        var local = MadridTime.LocalOf(startsAt);
        // DateTime.AddMonths clamps to the last day of the month (29 Feb + 12 months = 28 Feb).
        return MadridTime.ToInstant(local.AddMonths(PeriodMonths * years));
    }

    /// <summary>Period opened by a paid invoice: from the start of the invoice service period, 12 months long (spec, <c>invoice.paid</c>).</summary>
    public static PeriodSpan ForPaidInvoice(DateTimeOffset invoicePeriodStart) =>
        new(invoicePeriodStart, EndOfPeriod(invoicePeriodStart));

    /// <summary>Manual grant (cash, transfer, Bizum): starts at the Madrid midnight of the date the board enters.</summary>
    public static PeriodSpan ForManualGrant(DateOnly startDate)
    {
        var start = MadridTime.StartOfDay(startDate);
        return new PeriodSpan(start, EndOfPeriod(start));
    }

    /// <summary>
    /// Start of a renewal: the requested instant, but never inside the paid time that already exists, so periods stay
    /// contiguous and never overlap.
    /// </summary>
    public static DateTimeOffset RenewalStart(IEnumerable<PeriodSpan> existing, DateTimeOffset requestedStart)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var latestEnd = existing.Select(p => (DateTimeOffset?)p.EndsAt).Max();
        return latestEnd is { } end && end > requestedStart ? end : requestedStart;
    }

    /// <summary>
    /// The trial end for an invitation to renew a manual membership: the Checkout starts charging exactly when the paid
    /// period ends, so nothing overlaps (spec, alta manual).
    /// </summary>
    public static DateTimeOffset InvitationTrialEnd(PeriodSpan current) => current.EndsAt;

    /// <summary>Whole Madrid calendar days from <paramref name="today"/> until the period ends (0 on the last day, negative after).</summary>
    public static int DaysLeft(PeriodSpan period, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(period);
        return MadridTime.DateOf(period.EndsAt).DayNumber - today.DayNumber;
    }
}
