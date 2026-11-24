namespace Ams.Membership.Domain;

/// <summary>
/// Pure derivation of <see cref="MembershipState"/> (M3.3). No clock, no database: the caller passes <c>now</c>.
/// </summary>
/// <remarks>
/// Rules, in order:
/// <list type="number">
/// <item>Inside a paid period: failing subscription gives <c>PaymentPending</c>; scheduled or finished cancellation gives
/// <c>ScheduledCancellation</c>; otherwise <c>Member</c> (also manual memberships, which have no subscription).</item>
/// <item>No period covers <c>now</c> but one ended less than <see cref="RetryGrace"/> ago and the subscription is failing:
/// still <c>PaymentPending</c> (spec: Stripe retries 3 times in 7 days and the member stays a member meanwhile; the extra
/// day absorbs webhook lag). After that, or when Stripe cancelled, the period ends at its original date: <c>Expired</c>.</item>
/// <item>Otherwise, a period already ended: <c>Expired</c> (an open Checkout does not change that: renewing is not yet being a member).</item>
/// <item>Never had a period that started: <c>PaymentStarted</c> while a Checkout session is open, else <c>Registered</c>.</item>
/// </list>
/// The expiry job must not close a period whose account is still <c>PaymentPending</c> by rule 2.
/// </remarks>
internal static class MembershipStateCalculator
{
    /// <summary>Stripe retries a failed renewal 3 times in 7 days; one extra day for webhook delivery.</summary>
    public static readonly TimeSpan RetryGrace = TimeSpan.FromDays(8);

    public static MembershipState Calculate(MembershipFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var subscription = facts.Subscription;

        if (facts.Periods.Any(p => p.Contains(now)))
        {
            if (subscription is { IsFailing: true })
            {
                return MembershipState.PaymentPending;
            }

            if (subscription is not null && (subscription.CancelAtPeriodEnd || subscription.IsTerminated))
            {
                return MembershipState.ScheduledCancellation;
            }

            return MembershipState.Member;
        }

        var ended = facts.Periods.Where(p => p.EndsAt <= now).ToList();
        if (ended.Count > 0)
        {
            var lastEnd = ended.Max(p => p.EndsAt);
            return subscription is { IsFailing: true } && now < lastEnd + RetryGrace
                ? MembershipState.PaymentPending
                : MembershipState.Expired;
        }

        // Periods that have not started yet (a manual grant dated in the future) do not make anyone a member or an ex-member.
        return facts.OpenCheckoutExpiresAt is { } expires && expires > now
            ? MembershipState.PaymentStarted
            : MembershipState.Registered;
    }

    public static bool IsMember(MembershipFacts facts, DateTimeOffset now) => Calculate(facts, now).IsMember();
}
