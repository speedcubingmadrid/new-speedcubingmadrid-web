using global::Stripe;

namespace Ams.Stripe.Tests;

/// <summary>Fixtures: sanitised responses of Stripe test mode, API version <see cref="StripeApiVersion.Expected"/> (2026-12-11).</summary>
public class StripeMappingTests
{
    private static string Fixture(string name) => System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Subscription_period_comes_from_the_items()
    {
        var sub = StripeEntity.FromJson<Subscription>(Fixture("subscription.json"));
        var mapped = StripeMapping.Map(sub);

        Assert.Equal("sub_1Test", mapped.Id);
        Assert.Equal("cus_1Test", mapped.CustomerId);
        Assert.Equal("active", mapped.Status);
        Assert.True(mapped.CancelAtPeriodEnd);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797011146), mapped.CurrentPeriodStart);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1828547146), mapped.CurrentPeriodEnd);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1828547146), mapped.CancelAt);
        Assert.Null(mapped.EndedAt);
        Assert.Equal("price_1Test", mapped.PriceId);
        Assert.Equal("in_1Test", mapped.LatestInvoiceId);
        Assert.Equal("membership", mapped.Metadata["kind"]);
    }

    /// <summary>What the Customer Portal leaves with flexible billing: a <c>cancel_at</c> date and <c>cancel_at_period_end</c> false.</summary>
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public void A_cancellation_scheduled_by_flag_or_by_date_counts_as_scheduled(bool flag, bool date, bool expected)
    {
        var sub = StripeEntity.FromJson<Subscription>(Fixture("subscription.json"));
        sub.CancelAtPeriodEnd = flag;
        sub.CancelAt = date ? sub.CancelAt : null;

        Assert.Equal(expected, StripeMapping.Map(sub).CancelAtPeriodEnd);
    }

    [Fact]
    public void Invoice_maps_line_period_payment_intent_and_subscription()
    {
        var invoice = StripeEntity.FromJson<Invoice>(Fixture("invoice.json"));
        var intent = StripeMapping.PaymentIntentId(invoice);
        var mapped = StripeMapping.Map(invoice, intent, "ch_1Test");

        Assert.Equal("pi_1Test", intent);
        Assert.Equal("sub_1Test", mapped.SubscriptionId);
        Assert.Equal("subscription_create", mapped.BillingReason);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797011146), mapped.PeriodStart);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1828547146), mapped.PeriodEnd);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797011146), mapped.PaidAt);
        Assert.Equal(1000, mapped.AmountPaid);
        Assert.Equal(0, mapped.Tax);
        Assert.Equal("ch_1Test", mapped.ChargeId);
        Assert.Equal("ABCD-0001", mapped.Number);
    }
}
