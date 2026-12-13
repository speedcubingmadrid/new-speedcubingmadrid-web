using Ams.Membership.Infrastructure;

namespace Ams.Membership.Domain;

/// <summary>The period a paid invoice opens.</summary>
internal sealed record PeriodPlan(DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Cause);

/// <summary>What the expiry job does with one open period that has already ended.</summary>
internal enum ExpiryAction
{
    /// <summary>The period has not ended yet.</summary>
    NotYet = 0,

    /// <summary>A contiguous period follows: just close this one, the member did not lapse.</summary>
    Superseded = 1,

    /// <summary>The renewal charge is failing and Stripe is still retrying: leave it open (state is "payment pending").</summary>
    KeepForRetry = 2,

    /// <summary>Close it with <see cref="ExpiryDecision.Cause"/> and publish <c>MembershipEnded</c>.</summary>
    Expire = 3,
}

internal sealed record ExpiryDecision(ExpiryAction Action, string? Cause = null);

/// <summary>Pure rules applied by the Stripe webhook handlers and by the expiry job (M3.5); no database, no clock.</summary>
internal static class BillingPlanner
{
    /// <summary>
    /// Period opened by a paid invoice: 12 months from the invoice service period start (<see cref="PeriodCalculator"/>), pushed
    /// to the end of the paid time that already exists so periods never overlap. It is a <c>renewal</c> when Stripe says so
    /// (<c>subscription_cycle</c>) or when it continues an earlier period (an online payment after a manual grant); otherwise a <c>join</c>.
    /// </summary>
    public static PeriodPlan PlanPeriod(IReadOnlyCollection<PeriodSpan> existing, DateTimeOffset invoicePeriodStart, string? billingReason)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var start = PeriodCalculator.RenewalStart(existing, invoicePeriodStart);
        var continues = existing.Any(p => p.EndsAt <= start && start - p.EndsAt <= MembershipContinuity.MaxIgnoredGap);
        var renewal = billingReason == "subscription_cycle" || continues;
        return new PeriodPlan(start, PeriodCalculator.EndOfPeriod(start), renewal ? BillingValues.CauseRenewal : BillingValues.CauseJoin);
    }

    /// <summary>Refund state of a payment from the amount Stripe says was refunded (clamped to the gross amount).</summary>
    public static (decimal Refunded, string Status) ApplyRefund(decimal gross, decimal refunded, string currentStatus)
    {
        var amount = Math.Clamp(refunded, 0m, gross);
        if (gross > 0m && amount >= gross)
        {
            return (amount, BillingValues.PaymentRefunded);
        }

        return amount > 0m
            ? (amount, BillingValues.PaymentPartiallyRefunded)
            : (0m, currentStatus is BillingValues.PaymentRefunded or BillingValues.PaymentPartiallyRefunded ? BillingValues.PaymentPaid : currentStatus);
    }

    /// <summary>
    /// Decides what to do with <paramref name="period"/> at <paramref name="now"/>. <paramref name="all"/> holds every period of
    /// the account (including this one). Cancellation is the cause only for the latest period (the subscription is about it).
    /// </summary>
    public static ExpiryDecision DecideExpiry(PeriodSpan period, IReadOnlyCollection<PeriodSpan> all, SubscriptionFacts? subscription, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(all);
        if (period.EndsAt > now)
        {
            return new ExpiryDecision(ExpiryAction.NotYet);
        }

        var others = all.Where(p => p != period).ToList();
        if (others.Any(p => p.StartsAt <= period.EndsAt + MembershipContinuity.MaxIgnoredGap && p.EndsAt > period.EndsAt))
        {
            return new ExpiryDecision(ExpiryAction.Superseded);
        }

        // The subscription only speaks for the latest period; older gaps are over.
        if (subscription is { KeepsMembership: true } && others.All(p => p.EndsAt <= period.EndsAt))
        {
            return new ExpiryDecision(ExpiryAction.KeepForRetry);
        }

        var latest = all.Max(p => p.EndsAt) <= period.EndsAt;
        var cancelled = latest && subscription is { } s && (s.IsTerminated || s.CancelAtPeriodEnd);
        return new ExpiryDecision(ExpiryAction.Expire, cancelled ? BillingValues.EndCancelled : BillingValues.EndExpired);
    }
}
