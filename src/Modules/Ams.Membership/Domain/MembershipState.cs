namespace Ams.Membership.Domain;

/// <summary>
/// Derived state of an account (never stored). Only <see cref="Member"/>, <see cref="ScheduledCancellation"/> and
/// <see cref="PaymentPending"/> count as being a member, see <see cref="MembershipStates.IsMember"/>.
/// </summary>
internal enum MembershipState
{
    /// <summary>Has an account, never paid and no Checkout open.</summary>
    Registered = 0,

    /// <summary>Never was a member and has a Checkout session open.</summary>
    PaymentStarted = 1,

    /// <summary>Inside a paid period, renewing automatically (or a manual membership).</summary>
    Member = 2,

    /// <summary>Inside a paid period but the subscription will not renew (cancelled at period end).</summary>
    ScheduledCancellation = 3,

    /// <summary>The renewal charge failed and Stripe is retrying; still a member.</summary>
    PaymentPending = 4,

    /// <summary>Was a member, no longer is.</summary>
    Expired = 5,
}

internal static class MembershipStates
{
    public static bool IsMember(this MembershipState state) =>
        state is MembershipState.Member or MembershipState.ScheduledCancellation or MembershipState.PaymentPending;
}
