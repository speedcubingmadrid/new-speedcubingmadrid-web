using Ams.Stripe.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Stripe.Tests;

public class FakeStripeGatewayTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 19, 10, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => CancellationToken.None;

    private static CreateCheckoutSessionRequest Request(string? customerId = null) =>
        new(customerId, null, "acc-1", new Dictionary<string, string> { ["kind"] = "membership", ["account_id"] = "acc-1" }, "https://x/ok", "https://x/cancel");

    [Fact]
    public async Task Checkout_is_open_for_24_hours_and_keeps_reference_and_metadata()
    {
        var gateway = new FakeStripeGateway(_time);
        var session = await gateway.CreateSubscriptionCheckoutAsync(Request(), Ct);

        Assert.Equal("open", session.Status);
        Assert.Equal("acc-1", session.ClientReferenceId);
        Assert.Equal("membership", session.Metadata["kind"]);
        Assert.Equal(_time.GetUtcNow().AddHours(24), session.ExpiresAt);
        Assert.NotNull(session.Url);
        Assert.Equal(session, await gateway.GetCheckoutSessionAsync(session.Id, Ct));
    }

    [Fact]
    public async Task Completing_a_checkout_creates_subscription_invoice_charge_and_fees()
    {
        var gateway = new FakeStripeGateway(_time);
        var customer = await gateway.CreateCustomerAsync(new CreateCustomerRequest("a@example.org", "Ana", new Dictionary<string, string>()), Ct);
        var session = await gateway.CreateSubscriptionCheckoutAsync(Request(customer), Ct);

        var done = gateway.CompleteCheckout(session.Id, "Ana Prueba");

        var complete = await gateway.GetCheckoutSessionAsync(session.Id, Ct);
        Assert.Equal("complete", complete!.Status);
        Assert.Equal(done.SubscriptionId, complete.SubscriptionId);
        var sub = await gateway.GetSubscriptionAsync(done.SubscriptionId, Ct);
        Assert.Equal("active", sub!.Status);
        Assert.Equal(_time.GetUtcNow().AddYears(1), sub.CurrentPeriodEnd);
        var invoice = await gateway.GetInvoiceAsync(done.InvoiceId, Ct);
        Assert.Equal("subscription_create", invoice!.BillingReason);
        Assert.Equal(done.ChargeId, invoice.ChargeId);
        Assert.Equal(_time.GetUtcNow(), invoice.PeriodStart);
        var balance = await gateway.GetBalanceTransactionAsync(done.BalanceTransactionId, Ct);
        Assert.Equal((1000L, 25L, 975L), (balance!.Gross, balance.Fee, balance.Net));
    }

    [Fact]
    public async Task Renewal_moves_the_period_a_year_on()
    {
        var gateway = new FakeStripeGateway(_time);
        var session = await gateway.CreateSubscriptionCheckoutAsync(Request(), Ct);
        var done = gateway.CompleteCheckout(session.Id);
        var firstEnd = (await gateway.GetSubscriptionAsync(done.SubscriptionId, Ct))!.CurrentPeriodEnd;

        var invoice = gateway.Renew(done.SubscriptionId);

        Assert.Equal("subscription_cycle", invoice.BillingReason);
        Assert.Equal(firstEnd, invoice.PeriodStart);
        Assert.Equal(firstEnd!.Value.AddYears(1), (await gateway.GetSubscriptionAsync(done.SubscriptionId, Ct))!.CurrentPeriodEnd);
    }

    [Fact]
    public async Task Cancelling_at_period_end_keeps_the_subscription_active()
    {
        var gateway = new FakeStripeGateway(_time);
        var done = gateway.CompleteCheckout((await gateway.CreateSubscriptionCheckoutAsync(Request(), Ct)).Id);

        var atEnd = await gateway.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, Ct);
        Assert.True(atEnd.CancelAtPeriodEnd);
        Assert.Equal("active", atEnd.Status);

        var now = await gateway.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.Immediately, Ct);
        Assert.Equal("canceled", now.Status);
        Assert.NotNull(now.EndedAt);
    }

    [Fact]
    public async Task Resuming_undoes_a_scheduled_cancellation_and_fails_for_unknown_subscriptions()
    {
        var gateway = new FakeStripeGateway(_time);
        var done = gateway.CompleteCheckout((await gateway.CreateSubscriptionCheckoutAsync(Request(), Ct)).Id);
        await gateway.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, Ct);

        var resumed = await gateway.ResumeSubscriptionAsync(done.SubscriptionId, Ct);

        Assert.False(resumed.CancelAtPeriodEnd);
        Assert.Null(resumed.CancelAt);
        Assert.Equal("active", resumed.Status);
        var error = await Assert.ThrowsAsync<StripeGatewayException>(() => gateway.ResumeSubscriptionAsync("sub_nope", Ct));
        Assert.Equal(404, error.HttpStatus);
    }

    [Fact]
    public async Task Unknown_objects_return_null_and_failures_can_be_scripted()
    {
        var gateway = new FakeStripeGateway(_time);
        Assert.Null(await gateway.GetSubscriptionAsync("sub_nope", Ct));
        Assert.Null(await gateway.GetInvoiceAsync("in_nope", Ct));

        gateway.FailWith = new StripeGatewayException("boom");
        await Assert.ThrowsAsync<StripeGatewayException>(() => gateway.GetSubscriptionAsync("sub_x", Ct));
        Assert.Contains(nameof(IStripeGateway.GetSubscriptionAsync), gateway.Calls);
    }

    [Fact]
    public async Task Ids_are_deterministic()
    {
        var a = new FakeStripeGateway(_time);
        var b = new FakeStripeGateway(_time);
        Assert.Equal((await a.CreateSubscriptionCheckoutAsync(Request(), Ct)).Id, (await b.CreateSubscriptionCheckoutAsync(Request(), Ct)).Id);
    }
}
