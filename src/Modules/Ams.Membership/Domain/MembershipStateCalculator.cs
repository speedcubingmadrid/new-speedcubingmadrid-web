namespace Ams.Membership.Domain;

/// <summary>
/// Pure derivation of <see cref="MembershipState"/> (M3.3). No clock, no database: the caller passes <c>now</c>.
/// </summary>
/// <remarks>
/// Rules, in order:
/// <list type="number">
/// <item>Inside a paid period: failing subscription gives <c>PaymentPending</c>; scheduled or finished cancellation gives
/// <c>ScheduledCancellation</c>; otherwise <c>Member</c> (also manual memberships, which have no subscription).</item>
/// <item>No period covers <c>now</c> but Stripe keeps the subscription alive (<see cref="SubscriptionFacts.KeepsMembership"/>): failing gives
/// <c>PaymentPending</c> until Stripe cancels the subscription (board decision 2026-12-11: nobody stops being a member
/// while Stripe is still retrying), about to renew gives <c>Member</c>. Once Stripe cancels: <c>Expired</c>. There is no time
/// limit of our own on purpose: how many retries and for how long is decided only in the Stripe dashboard.</item>
/// <item>Otherwise, a period already ended: <c>Expired</c> (an open Checkout does not change that: renewing is not yet being a member).</item>
/// <item>Never had a period that started: <c>PaymentStarted</c> while a Checkout session is open, else <c>Registered</c>.</item>
/// </list>
/// The expiry job must not close a period kept alive by rule 2.
/// </remarks>
internal static class MembershipStateCalculator
{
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

        if (facts.Periods.Any(p => p.EndsAt <= now))
        {
            if (subscription is not { KeepsMembership: true })
            {
                return MembershipState.Expired;
            }

            return subscription.IsFailing ? MembershipState.PaymentPending : MembershipState.Member;
        }

        // Periods that have not started yet (a manual grant dated in the future) do not make anyone a member or an ex-member.
        return facts.OpenCheckoutExpiresAt is { } expires && expires > now
            ? MembershipState.PaymentStarted
            : MembershipState.Registered;
    }

    public static bool IsMember(MembershipFacts facts, DateTimeOffset now) => Calculate(facts, now).IsMember();
}
