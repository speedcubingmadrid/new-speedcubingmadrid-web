using System.Text.Json;
using global::Stripe;

namespace Ams.Stripe;

/// <summary>Signature check and minimal parsing shared by the real and the fake gateway (no network).</summary>
internal static class StripeWebhookParser
{
    public static StripeWebhookEvent Construct(string payload, string? signatureHeader, string? secret, int toleranceSeconds, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new StripeNotConfiguredException("Stripe:WebhookSecret");
        }

        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            throw new StripeSignatureException("Missing Stripe-Signature header.");
        }

        try
        {
            EventUtility.ValidateSignature(payload, signatureHeader, secret, toleranceSeconds, now.ToUnixTimeSeconds());
        }
        catch (StripeException ex)
        {
            // Stripe.net reports malformed headers and stale timestamps by exception.
            throw new StripeSignatureException(ex.Message);
        }

        return Parse(payload);
    }

    internal static StripeWebhookEvent Parse(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var id = root.GetProperty("id").GetString() ?? throw new JsonException("id");
            var type = root.GetProperty("type").GetString() ?? throw new JsonException("type");
            var created = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("created").GetInt64());
            var live = root.TryGetProperty("livemode", out var lm) && lm.ValueKind == JsonValueKind.True;
            var apiVersion = root.TryGetProperty("api_version", out var av) && av.ValueKind == JsonValueKind.String ? av.GetString() : null;

            var objectType = string.Empty;
            string? objectId = null;
            Dictionary<string, string> metadata = new(StringComparer.Ordinal);
            if (root.TryGetProperty("data", out var data) && data.TryGetProperty("object", out var obj) && obj.ValueKind == JsonValueKind.Object)
            {
                objectType = obj.TryGetProperty("object", out var ot) && ot.ValueKind == JsonValueKind.String ? ot.GetString() ?? string.Empty : string.Empty;
                objectId = obj.TryGetProperty("id", out var oi) && oi.ValueKind == JsonValueKind.String ? oi.GetString() : null;
                if (obj.TryGetProperty("metadata", out var md) && md.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in md.EnumerateObject())
                    {
                        metadata[p.Name] = p.Value.ValueKind == JsonValueKind.String
                            ? p.Value.GetString() ?? string.Empty
                            : p.Value.ToString();
                    }
                }
            }

            return new StripeWebhookEvent(id, type, created, live, apiVersion, objectType, objectId, metadata, payload);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // The signature was valid, so this is a payload we do not understand: surface it as a gateway error (500, Stripe retries).
            throw new StripeGatewayException("Webhook payload is not a Stripe event.", ex);
        }
    }
}
