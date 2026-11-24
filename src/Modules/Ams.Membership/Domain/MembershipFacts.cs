namespace Ams.Membership.Domain;

/// <summary>A paid span. <see cref="EndsAt"/> is exclusive; early closes already truncated it.</summary>
internal sealed record PeriodSpan(DateTimeOffset StartsAt, DateTimeOffset EndsAt)
{
    public bool Contains(DateTimeOffset instant) => StartsAt <= instant && instant < EndsAt;
}

/// <summary>What the state rules need to know about the Stripe subscription (status strings are Stripe's).</summary>
internal sealed record SubscriptionFacts(string Status, bool CancelAtPeriodEnd)
{
    /// <summary>A renewal charge failed and Stripe is still retrying (<c>past_due</c>), or gave up without cancelling (<c>unpaid</c>).</summary>
    public bool IsFailing => Status is "past_due" or "unpaid";

    /// <summary>Stripe will never charge it again.</summary>
    public bool IsTerminated => Status is "canceled" or "incomplete_expired";
}

/// <summary>Everything <see cref="MembershipStateCalculator"/> reads. Built by the application layer from the database.</summary>
/// <param name="Periods">All periods of the account, any order.</param>
/// <param name="Subscription">The latest subscription, if any (manual memberships have none).</param>
/// <param name="OpenCheckoutExpiresAt">Expiry of the Checkout session the member opened and has not completed, if any.</param>
internal sealed record MembershipFacts(
    IReadOnlyList<PeriodSpan> Periods,
    SubscriptionFacts? Subscription,
    DateTimeOffset? OpenCheckoutExpiresAt);
