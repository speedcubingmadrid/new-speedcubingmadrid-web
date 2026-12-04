using Ams.Membership.Billing;

namespace Ams.Membership.Tests;

[Collection(nameof(WebhookRejectionThrottleTests))] // the throttle is process-wide state
public sealed class WebhookRejectionThrottleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void First_rejection_is_recorded_then_the_window_only_counts_and_the_next_row_carries_the_count()
    {
        StripeWebhookEndpoint.RejectionThrottle.Reset();

        Assert.True(StripeWebhookEndpoint.RejectionThrottle.TryTake(T0, out var first));
        Assert.Equal(1, first);

        for (var i = 1; i <= 4; i++)
        {
            Assert.False(StripeWebhookEndpoint.RejectionThrottle.TryTake(T0.AddMinutes(i), out _));
        }

        Assert.True(StripeWebhookEndpoint.RejectionThrottle.TryTake(T0.AddMinutes(10), out var next));
        Assert.Equal(5, next); // the 4 throttled ones plus this one
    }
}
