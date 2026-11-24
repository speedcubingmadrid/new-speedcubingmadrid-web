namespace Ams.Stripe;

/// <summary>Configuration bound from the <c>Stripe</c> section (env var form: <c>Stripe__SecretKey</c>).</summary>
public sealed class StripeOptions
{
    public const string SectionName = "Stripe";
    public const string DefaultPriceLookupKey = "membership_yearly";

    /// <summary>Secret (<c>sk_</c>) or restricted (<c>rk_</c>) API key. Empty until U-04 is done: calls then fail with <see cref="StripeNotConfiguredException"/>.</summary>
    public string? SecretKey { get; set; }

    /// <summary>Signing secret (<c>whsec_</c>) of the webhook endpoint (or of <c>stripe listen</c> locally).</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>Lookup key of the yearly membership price (changing the fee = a new price with the same key).</summary>
    public string PriceLookupKey { get; set; } = DefaultPriceLookupKey;

    /// <summary>Where the Customer Portal sends the member back to (absolute URL), e.g. <c>https://.../cuenta/socio</c>.</summary>
    public string? PortalReturnUrl { get; set; }

    /// <summary>Maximum age of a webhook signature timestamp (replay protection).</summary>
    public int WebhookToleranceSeconds { get; set; } = 300;

    /// <summary>Retries of the Stripe SDK on network errors and 409/429/5xx (idempotency keys make them safe).</summary>
    public int MaxNetworkRetries { get; set; } = 2;

    /// <summary>
    /// Local development only (<c>Stripe__Simulator=true</c>): the gateway is the in-memory <c>FakeStripeGateway</c> and the
    /// API serves a fake Checkout and Customer Portal under <c>/api/dev/stripe</c>. Refused when <c>App:Mode=Production</c>.
    /// </summary>
    public bool Simulator { get; set; }
}
