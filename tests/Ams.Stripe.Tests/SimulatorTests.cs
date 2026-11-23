using Ams.Stripe.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Stripe.Tests;

/// <summary>The dev simulator switch (<c>Stripe:Simulator</c>) and the fake helpers the simulator pages use.</summary>
public class SimulatorTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static CancellationToken Ct => CancellationToken.None;

    [Fact]
    public void Simulator_in_production_is_refused_at_startup_validation()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config(("Stripe:Simulator", "true"), ("App:Mode", "Production")));
        using var provider = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<StripeOptions>>().Value);
        Assert.Contains("Simulator", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Simulator_registers_the_shared_fake_with_urls_pointing_to_the_simulator_pages()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config(("Stripe:Simulator", "true"), ("App:Mode", "Staging"), ("App:PublicBaseUrl", "https://localhost/")));
        using var provider = services.BuildServiceProvider();

        var gateway = provider.GetRequiredService<IStripeGateway>();
        var fake = Assert.IsType<FakeStripeGateway>(gateway);
        Assert.Same(fake, provider.GetRequiredService<IStripeGateway>());

        var session = await gateway.CreateSubscriptionCheckoutAsync(
            new CreateCheckoutSessionRequest(null, "a@example.org", "acc", new Dictionary<string, string>(), "https://x/ok", "https://x/ko"), Ct);
        Assert.Equal($"https://localhost/api/dev/stripe/checkout/{session.Id}", session.Url);
        var portal = await gateway.CreatePortalSessionAsync("cus_1", Ct);
        Assert.Equal("https://localhost/api/dev/stripe/portal/cus_1", portal.Url);
    }

    [Fact]
    public void Without_the_switch_the_real_gateway_is_used()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config());
        using var provider = services.BuildServiceProvider();
        Assert.IsNotType<FakeStripeGateway>(provider.GetRequiredService<IStripeGateway>());
    }

    [Fact]
    public async Task Fake_helpers_for_the_portal_and_refunds()
    {
        var fake = new FakeStripeGateway(new FakeTimeProvider(new DateTimeOffset(2026, 11, 19, 10, 0, 0, TimeSpan.Zero)));
        var request = new CreateCheckoutSessionRequest(null, null, "acc", new Dictionary<string, string> { ["kind"] = "membership" }, "https://x/ok?s={CHECKOUT_SESSION_ID}", "https://x/ko");
        var session = await fake.CreateSubscriptionCheckoutAsync(request, Ct);
        Assert.Equal("https://x/ko", fake.CheckoutRequestOf(session.Id)!.CancelUrl);

        var done = fake.CompleteCheckout(session.Id);
        Assert.Equal(done.SubscriptionId, fake.SubscriptionOf(done.CustomerId)!.Id);

        await fake.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, Ct);
        Assert.True(fake.Subscriptions[done.SubscriptionId].CancelAtPeriodEnd);
        Assert.False(fake.Reactivate(done.SubscriptionId).CancelAtPeriodEnd);

        var failed = fake.FailPayment(done.SubscriptionId);
        Assert.Equal("open", failed.Status);
        Assert.Equal("past_due", fake.Subscriptions[done.SubscriptionId].Status);
        fake.Renew(done.SubscriptionId);
        Assert.Equal("active", fake.Subscriptions[done.SubscriptionId].Status);

        Assert.Equal(400, fake.Refund(done.ChargeId, 400).AmountRefunded);
        Assert.Equal(1000, fake.Refund(done.ChargeId, 5000).AmountRefunded);

        var evt = fake.BuildWebhookEvent("invoice.paid", "invoice", done.InvoiceId);
        Assert.Equal("invoice.paid", evt.Type);
        Assert.Equal(done.InvoiceId, evt.ObjectId);
        Assert.NotEqual(evt.Id, fake.BuildWebhookEvent("invoice.paid", "invoice", done.InvoiceId).Id);
    }

    [Fact]
    public async Task Id_namespace_keeps_ids_of_different_runs_apart()
    {
        var a = new FakeStripeGateway { IdNamespace = "aaaaaa_" };
        var b = new FakeStripeGateway { IdNamespace = "bbbbbb_" };
        var customer = new CreateCustomerRequest("x@example.org", null, new Dictionary<string, string>());
        Assert.NotEqual(await a.CreateCustomerAsync(customer, Ct), await b.CreateCustomerAsync(customer, Ct));
    }

    [Fact]
    public async Task Concurrent_use_of_one_fake_does_not_lose_or_duplicate_anything()
    {
        var fake = new FakeStripeGateway();
        var request = new CreateCheckoutSessionRequest(null, null, "acc", new Dictionary<string, string>(), "https://x/ok", "https://x/ko");
        var sessions = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => fake.CreateSubscriptionCheckoutAsync(request, Ct)));
        Assert.Equal(50, sessions.Select(s => s.Id).Distinct().Count());

        var subs = await Task.WhenAll(sessions.Select(s => Task.Run(() => fake.CompleteCheckout(s.Id).SubscriptionId)));
        Assert.Equal(50, subs.Distinct().Count());

        // Concurrent renewals of one subscription: each makes its own invoice, none is lost.
        var sub = subs[0];
        var invoices = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => fake.Renew(sub).Id)));
        Assert.Equal(20, invoices.Distinct().Count());
        Assert.All(invoices, id => Assert.Contains(id, fake.Invoices.Keys));
    }
}
