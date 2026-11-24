using global::Stripe;

namespace Ams.Stripe;

/// <summary>
/// The Stripe API version every request is sent with (Q-006). <c>Stripe.net</c> pins it per SDK release and sends it as
/// <c>Stripe-Version</c>; it is not configurable, so upgrading the package is what moves it. A unit test compares
/// <see cref="Pinned"/> with <see cref="Expected"/> so an upgrade forces a review of the mapping (items-level periods,
/// invoice payments) and of the webhook endpoint API version in the Stripe dashboard.
/// </summary>
public static class StripeApiVersion
{
    /// <summary>The version recorded when the mapping was written (package <c>Stripe.net</c> 53.1.0).</summary>
    public const string Expected = "2026-10-28.endive";

    /// <summary>The version the installed SDK sends.</summary>
    public static string Pinned => StripeConfiguration.ApiVersion;
}
