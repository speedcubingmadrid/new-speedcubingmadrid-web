namespace Ams.Stripe.Tests;

public class StripeApiVersionTests
{
    [Fact]
    public void Sdk_api_version_is_the_one_the_mapping_was_written_for()
    {
        // Failing here after a Stripe.net upgrade means: re-check StripeMapping against the new API version (Q-006),
        // update StripeApiVersion.Expected, docs/technical/stripe.md and the webhook endpoint version in the dashboard.
        Assert.Equal(StripeApiVersion.Expected, StripeApiVersion.Pinned);
    }

    [Fact]
    public void Pinned_version_is_not_older_than_basil()
    {
        // current_period_end moved to subscription items in 2025-03-31.basil.
        Assert.True(string.CompareOrdinal(StripeApiVersion.Pinned[..10], "2025-03-31") >= 0, StripeApiVersion.Pinned);
    }
}
