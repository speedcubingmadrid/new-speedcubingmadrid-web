using Ams.Stripe.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Stripe.Tests;

public class WebhookTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 19, 10, 0, 0, TimeSpan.Zero));

    private FakeStripeGateway Gateway() => new(_time);

    [Fact]
    public void Valid_signature_parses_the_event_and_its_metadata()
    {
        var gateway = Gateway();
        var payload = gateway.BuildEvent("evt_1", "invoice.paid", "invoice", "in_9", new Dictionary<string, string> { ["kind"] = "membership", ["account_id"] = "a1" });

        var evt = gateway.ConstructWebhookEvent(payload, gateway.SignWebhook(payload));

        Assert.Equal("evt_1", evt.Id);
        Assert.Equal("invoice.paid", evt.Type);
        Assert.Equal("invoice", evt.ObjectType);
        Assert.Equal("in_9", evt.ObjectId);
        Assert.Equal("membership", evt.Metadata["kind"]);
        Assert.Equal(payload, evt.Payload);
        Assert.False(evt.LiveMode);
        Assert.Equal(_time.GetUtcNow(), evt.Created);
    }

    [Fact]
    public void Tampered_body_is_rejected()
    {
        var gateway = Gateway();
        var payload = gateway.BuildEvent("evt_1", "invoice.paid", "invoice", "in_9");
        var header = gateway.SignWebhook(payload);
        Assert.Throws<StripeSignatureException>(() => gateway.ConstructWebhookEvent(payload.Replace("in_9", "in_8", StringComparison.Ordinal), header));
    }

    [Fact]
    public void Wrong_secret_is_rejected()
    {
        var gateway = Gateway();
        var payload = gateway.BuildEvent("evt_1", "invoice.paid", "invoice", "in_9");
        var header = gateway.SignWebhook(payload);
        gateway.WebhookSecret = "whsec_other";
        Assert.Throws<StripeSignatureException>(() => gateway.ConstructWebhookEvent(payload, header));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("t=abc,v1=zzz")]
    public void Missing_or_malformed_header_is_rejected(string? header)
    {
        var gateway = Gateway();
        var payload = gateway.BuildEvent("evt_1", "invoice.paid", "invoice", "in_9");
        Assert.Throws<StripeSignatureException>(() => gateway.ConstructWebhookEvent(payload, header));
    }

    [Fact]
    public void Stale_signature_is_rejected()
    {
        var gateway = Gateway();
        var payload = gateway.BuildEvent("evt_1", "invoice.paid", "invoice", "in_9");
        var header = gateway.SignWebhook(payload);
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Throws<StripeSignatureException>(() => gateway.ConstructWebhookEvent(payload, header));
    }

    [Fact]
    public void Valid_signature_over_a_non_event_body_is_a_gateway_error()
    {
        var gateway = Gateway();
        const string payload = "{\"hello\":1}";
        Assert.Throws<StripeGatewayException>(() => gateway.ConstructWebhookEvent(payload, gateway.SignWebhook(payload)));
    }
}
