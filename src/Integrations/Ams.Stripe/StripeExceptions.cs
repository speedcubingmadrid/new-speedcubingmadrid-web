namespace Ams.Stripe;

/// <summary>A gateway call was made but <c>Stripe:SecretKey</c> (or <c>Stripe:WebhookSecret</c>) is not configured.</summary>
public sealed class StripeNotConfiguredException(string setting)
    : InvalidOperationException($"Stripe is not configured: {setting} is empty.")
{
    public string Setting { get; } = setting;
}

/// <summary>The webhook signature is missing, malformed, stale or does not match. Answer 400, never process the body.</summary>
public sealed class StripeSignatureException(string message) : Exception(message);

/// <summary>Stripe rejected a call or could not be reached. The message never contains keys or request bodies.</summary>
public sealed class StripeGatewayException(string message, Exception? inner = null, string? stripeCode = null, int? httpStatus = null)
    : Exception(message, inner)
{
    public string? StripeCode { get; } = stripeCode;

    public int? HttpStatus { get; } = httpStatus;
}
