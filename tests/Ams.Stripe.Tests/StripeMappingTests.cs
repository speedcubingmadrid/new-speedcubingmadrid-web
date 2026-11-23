using global::Stripe;

namespace Ams.Stripe.Tests;

public class StripeMappingTests
{
    private static string Fixture(string name) => System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Subscription_period_comes_from_the_items()
    {
        var sub = StripeEntity.FromJson<Subscription>(Fixture("subscription-basil.json"));
        var mapped = StripeMapping.Map(sub);

        Assert.Equal("sub_1Test", mapped.Id);
        Assert.Equal("cus_1Test", mapped.CustomerId);
        Assert.Equal("active", mapped.Status);
        Assert.True(mapped.CancelAtPeriodEnd);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1769904000), mapped.CurrentPeriodStart);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1801440000), mapped.CurrentPeriodEnd);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1801440000), mapped.CancelAt);
        Assert.Null(mapped.EndedAt);
        Assert.Equal("price_1Test", mapped.PriceId);
        Assert.Equal("in_1Test", mapped.LatestInvoiceId);
        Assert.Equal("membership", mapped.Metadata["kind"]);
    }

    [Fact]
    public void Invoice_maps_line_period_payment_intent_and_subscription()
    {
        var invoice = StripeEntity.FromJson<Invoice>(Fixture("invoice-basil.json"));
        var intent = StripeMapping.PaymentIntentId(invoice);
        var mapped = StripeMapping.Map(invoice, intent, "ch_1Test");

        Assert.Equal("pi_1Test", intent);
        Assert.Equal("sub_1Test", mapped.SubscriptionId);
        Assert.Equal("subscription_create", mapped.BillingReason);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1769904000), mapped.PeriodStart);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1801440000), mapped.PeriodEnd);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1769904010), mapped.PaidAt);
        Assert.Equal(1000, mapped.AmountPaid);
        Assert.Equal(0, mapped.Tax);
        Assert.Equal("ch_1Test", mapped.ChargeId);
        Assert.Equal("ABCD-0001", mapped.Number);
    }
}
