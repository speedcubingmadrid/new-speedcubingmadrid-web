using System.Text;
using Ams.SharedKernel.Auditing;
using Ams.Stripe;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Billing;

/// <summary>
/// <c>POST /webhooks/stripe</c> (M3.5): raw body, <c>Stripe-Signature</c>, no session and no CSRF (the path is outside <c>/api</c>
/// and Stripe signs the body instead). Caddy routes <c>/webhooks/*</c> to the API.
/// </summary>
internal static partial class StripeWebhookEndpoint
{
    public const string Path = "/webhooks/stripe";

    /// <summary>Stripe events are a few KB; anything bigger is not from Stripe.</summary>
    private const int MaxBodyBytes = 1_048_576;

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Path, Handle).AllowAnonymous();
        return endpoints;
    }

    private static async Task<IResult> Handle(
        HttpContext http,
        IStripeGateway stripe,
        StripeWebhookProcessor processor,
        IAuditLog audit,
        TimeProvider time,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(StripeWebhookEndpoint).FullName!);
        http.Response.Headers.CacheControl = "no-store";

        var body = await ReadBodyAsync(http.Request, ct);
        if (body is null)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, "payload_too_large");
        }

        StripeWebhookEvent evt;
        try
        {
            evt = stripe.ConstructWebhookEvent(body, http.Request.Headers["Stripe-Signature"].FirstOrDefault());
        }
        catch (StripeSignatureException)
        {
            // The endpoint is public, so an audit row per bad request would be a flooding vector: at most one row per window,
            // carrying how many were rejected since the previous row (read by the board security alert job, D-055).
            LogBadSignature(logger);
            if (RejectionThrottle.TryTake(time.GetUtcNow(), out var count))
            {
                await audit.RecordAsync(SecurityAuditActions.WebhookRejected, "webhook", "stripe", new { count, reason = "invalid_signature" }, ct);
            }

            return Problem(StatusCodes.Status400BadRequest, "invalid_signature");
        }
        catch (StripeNotConfiguredException)
        {
            LogNotConfigured(logger);
            return Problem(StatusCodes.Status500InternalServerError, "webhook_not_configured");
        }
        catch (StripeGatewayException)
        {
            // Valid signature, payload that is not an event we understand: let Stripe retry and the alerting see it.
            LogBadPayload(logger);
            return Problem(StatusCodes.Status500InternalServerError, "processing_failed");
        }

        try
        {
            var result = await processor.ProcessAsync(evt, ct);
            return TypedResults.Ok(new { status = StatusName(result.Status) });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The processor already rolled back, stored the error and logged it; Stripe retries.
            return Problem(StatusCodes.Status500InternalServerError, "processing_failed");
        }
    }

    private static string StatusName(WebhookStatus status) => status switch
    {
        WebhookStatus.Processed => "processed",
        WebhookStatus.Duplicate => "duplicate",
        WebhookStatus.Ignored => "ignored",
        _ => "unknown_account",
    };

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Problem(int status, string code) =>
        TypedResults.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>The raw body as text, or null when it exceeds <see cref="MaxBodyBytes"/>. The signature covers the exact bytes.</summary>
    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBodyBytes)
            {
                return null;
            }
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Process-wide throttle for rejected-webhook audit rows: the first rejection of a window is recorded with the count of
    /// rejections since the previous row; the rest of the window only counts.</summary>
    internal static class RejectionThrottle
    {
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
        private static readonly Lock Gate = new();
        private static DateTimeOffset _lastRecorded = DateTimeOffset.MinValue;
        private static int _pending;

        public static bool TryTake(DateTimeOffset now, out int count)
        {
            lock (Gate)
            {
                _pending++;
                if (now - _lastRecorded < Window)
                {
                    count = 0;
                    return false;
                }

                count = _pending;
                _pending = 0;
                _lastRecorded = now;
                return true;
            }
        }

        /// <summary>Tests only.</summary>
        internal static void Reset()
        {
            lock (Gate)
            {
                _lastRecorded = DateTimeOffset.MinValue;
                _pending = 0;
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Stripe webhook rejected: invalid or missing signature")]
    private static partial void LogBadSignature(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Stripe webhook received but Stripe:WebhookSecret is not configured")]
    private static partial void LogNotConfigured(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Stripe webhook has a valid signature but an unreadable payload")]
    private static partial void LogBadPayload(ILogger logger);
}
