using System.Globalization;
using System.Net;
using System.Text;
using Ams.Membership.Billing;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Simulator;

/// <summary>
/// Local-development Stripe simulator (<c>Stripe:Simulator=true</c>): a fake Checkout page and a fake Customer Portal under
/// <c>/api/dev/stripe</c>, so the join flow can be walked in a browser without Stripe keys. The pages change the shared
/// <see cref="FakeStripeGateway"/> and hand the matching events to the same <see cref="StripeWebhookProcessor"/> the real
/// webhook uses (in-process, no signature). The routes always exist but answer 404 unless the simulator is on, and the
/// simulator itself is refused at start-up when <c>App:Mode=Production</c>. Forms carry an antiforgery token (the Identity
/// pipeline requires it anyway for signed-in browsers). Pages are Spanish and say they are not Stripe.
/// </summary>
internal static class StripeSimulatorEndpoints
{
    public const string BasePath = "/api/dev/stripe";

    private const string DefaultReturnUrl = "/cuenta?tab=socio";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(BasePath).AllowAnonymous();
        group.MapGet("/checkout/{sessionId}", CheckoutPage);
        group.MapPost("/checkout/{sessionId}", CheckoutAction);
        group.MapGet("/portal/{customerId}", PortalPage);
        group.MapPost("/portal/{customerId}", PortalAction);
        return endpoints;
    }

    // ---- checkout ----

    private static async Task<IResult> CheckoutPage(string sessionId, string? error, HttpContext http, IOptions<StripeOptions> options, IStripeGateway gateway, IAntiforgery antiforgery)
    {
        if (!TryGetFake(options, gateway, out var fake))
        {
            return TypedResults.NotFound();
        }

        if (!fake.Sessions.TryGetValue(sessionId, out var session))
        {
            return Html(StatusCodes.Status404NotFound, Layout("Sesión no encontrada", "<p>La sesión de pago no existe (el simulador se reinicia con la API).</p>"));
        }

        var request = fake.CheckoutRequestOf(sessionId);
        if (session.Status != "open")
        {
            var next = request is null ? DefaultReturnUrl : SuccessUrl(request, sessionId);
            return Html(StatusCodes.Status200OK, Layout("Pago ya procesado", $"<p>Esta sesión está en estado <b>{H(session.Status)}</b>.</p><p><a href=\"{H(next)}\">Continuar</a></p>"));
        }

        var token = antiforgery.GetAndStoreTokens(http).RequestToken;
        var amount = (fake.FeeCents / 100m).ToString("N2", CultureInfo.GetCultureInfo("es-ES"));
        var body = new StringBuilder()
            .Append("<p>Cuota anual de socio de la AMS</p>")
            .Append(CultureInfo.InvariantCulture, $"<p class=\"amount\">{H(amount)} &euro; / año</p>")
            .Append(error == "declined" ? "<p class=\"error\">Pago rechazado (simulado). Prueba de nuevo o cancela.</p>" : string.Empty)
            .Append(CultureInfo.InvariantCulture, $"<form method=\"post\"><input type=\"hidden\" name=\"{H(FormFieldName(http))}\" value=\"{H(token)}\">")
            .Append("<button name=\"action\" value=\"pay\">Pagar (tarjeta correcta)</button> ")
            .Append("<button name=\"action\" value=\"decline\">Pago rechazado</button> ")
            .Append("<button name=\"action\" value=\"cancel\" class=\"secondary\">Cancelar</button></form>")
            .ToString();
        return Html(StatusCodes.Status200OK, Layout("Simulador de pago", body));
    }

    private static async Task<IResult> CheckoutAction(
        string sessionId, HttpContext http, IOptions<StripeOptions> options, IStripeGateway gateway, IAntiforgery antiforgery, StripeWebhookProcessor processor)
    {
        if (!TryGetFake(options, gateway, out var fake))
        {
            return TypedResults.NotFound();
        }

        if (!await antiforgery.IsRequestValidAsync(http))
        {
            return Html(StatusCodes.Status400BadRequest, Layout("Petición no válida", "<p>Falta el token del formulario. Vuelve a abrir la página.</p>"));
        }

        if (!fake.Sessions.TryGetValue(sessionId, out var session))
        {
            return TypedResults.NotFound();
        }

        var request = fake.CheckoutRequestOf(sessionId);
        var action = (await http.Request.ReadFormAsync(http.RequestAborted))["action"].ToString();
        switch (action)
        {
            case "cancel":
                return new SeeOther(request?.CancelUrl ?? DefaultReturnUrl);
            case "decline":
                return new SeeOther($"{BasePath}/checkout/{Uri.EscapeDataString(sessionId)}?error=declined");
            case "pay":
                if (session.Status == "open")
                {
                    var done = fake.CompleteCheckout(sessionId);
                    var ct = http.RequestAborted;
                    await processor.ProcessAsync(fake.BuildWebhookEvent("checkout.session.completed", "checkout.session", sessionId, session.Metadata), ct);
                    await processor.ProcessAsync(fake.BuildWebhookEvent("invoice.paid", "invoice", done.InvoiceId), ct);
                }

                return new SeeOther(request is null ? DefaultReturnUrl : SuccessUrl(request, sessionId));
            default:
                return Html(StatusCodes.Status400BadRequest, Layout("Petición no válida", "<p>Acción desconocida.</p>"));
        }
    }

    private static string SuccessUrl(CreateCheckoutSessionRequest request, string sessionId) =>
        request.SuccessUrl.Replace("{CHECKOUT_SESSION_ID}", Uri.EscapeDataString(sessionId), StringComparison.Ordinal);

    // ---- portal ----

    private static async Task<IResult> PortalPage(string customerId, string? done, HttpContext http, IOptions<StripeOptions> options, IStripeGateway gateway, IAntiforgery antiforgery)
    {
        if (!TryGetFake(options, gateway, out var fake))
        {
            return TypedResults.NotFound();
        }

        var subscription = fake.SubscriptionOf(customerId);
        if (subscription is null)
        {
            return Html(StatusCodes.Status404NotFound, Layout("Portal del cliente", "<p>Este cliente no tiene suscripción en el simulador.</p>"));
        }

        var token = antiforgery.GetAndStoreTokens(http).RequestToken;
        var returnUrl = options.Value.PortalReturnUrl ?? DefaultReturnUrl;
        var end = subscription.CurrentPeriodEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
        var body = new StringBuilder()
            .Append(done is { Length: > 0 } ? $"<p class=\"ok\">Hecho: {H(done)}.</p>" : string.Empty)
            .Append(CultureInfo.InvariantCulture, $"<p>Suscripción <code>{H(subscription.Id)}</code>: estado <b>{H(subscription.Status)}</b>, ")
            .Append(subscription.CancelAtPeriodEnd ? "baja programada al final del periodo" : "se renueva automáticamente")
            .Append(CultureInfo.InvariantCulture, $", fin del periodo {H(end)}.</p>")
            .Append(CultureInfo.InvariantCulture, $"<form method=\"post\"><input type=\"hidden\" name=\"{H(FormFieldName(http))}\" value=\"{H(token)}\">")
            .Append("<button name=\"action\" value=\"cancel\">Programar baja al final del periodo</button> ")
            .Append("<button name=\"action\" value=\"reactivate\">Reactivar</button> ")
            .Append("<button name=\"action\" value=\"fail\">Simular fallo de renovación</button> ")
            .Append("<button name=\"action\" value=\"renew\">Simular renovación</button></form>")
            .Append(CultureInfo.InvariantCulture, $"<p><a href=\"{H(returnUrl)}\">Volver</a></p>")
            .ToString();
        return Html(StatusCodes.Status200OK, Layout("Simulador del portal de cliente", body));
    }

    private static async Task<IResult> PortalAction(
        string customerId, HttpContext http, IOptions<StripeOptions> options, IStripeGateway gateway, IAntiforgery antiforgery, StripeWebhookProcessor processor)
    {
        if (!TryGetFake(options, gateway, out var fake))
        {
            return TypedResults.NotFound();
        }

        if (!await antiforgery.IsRequestValidAsync(http))
        {
            return Html(StatusCodes.Status400BadRequest, Layout("Petición no válida", "<p>Falta el token del formulario. Vuelve a abrir la página.</p>"));
        }

        var subscription = fake.SubscriptionOf(customerId);
        if (subscription is null)
        {
            return TypedResults.NotFound();
        }

        var ct = http.RequestAborted;
        var action = (await http.Request.ReadFormAsync(ct))["action"].ToString();
        var metadata = subscription.Metadata;
        switch (action)
        {
            case "cancel":
                await fake.CancelSubscriptionAsync(subscription.Id, SubscriptionCancellation.AtPeriodEnd, ct);
                await processor.ProcessAsync(fake.BuildWebhookEvent("customer.subscription.updated", "subscription", subscription.Id, metadata), ct);
                break;
            case "reactivate":
                fake.Reactivate(subscription.Id);
                await processor.ProcessAsync(fake.BuildWebhookEvent("customer.subscription.updated", "subscription", subscription.Id, metadata), ct);
                break;
            case "fail":
                var failed = fake.FailPayment(subscription.Id);
                await processor.ProcessAsync(fake.BuildWebhookEvent("invoice.payment_failed", "invoice", failed.Id), ct);
                await processor.ProcessAsync(fake.BuildWebhookEvent("customer.subscription.updated", "subscription", subscription.Id, metadata), ct);
                break;
            case "renew":
                var renewal = fake.Renew(subscription.Id);
                await processor.ProcessAsync(fake.BuildWebhookEvent("customer.subscription.updated", "subscription", subscription.Id, metadata), ct);
                await processor.ProcessAsync(fake.BuildWebhookEvent("invoice.paid", "invoice", renewal.Id), ct);
                break;
            default:
                return Html(StatusCodes.Status400BadRequest, Layout("Petición no válida", "<p>Acción desconocida.</p>"));
        }

        return new SeeOther($"{BasePath}/portal/{Uri.EscapeDataString(customerId)}?done={Uri.EscapeDataString(action)}");
    }

    // ---- helpers ----

    private static bool TryGetFake(IOptions<StripeOptions> options, IStripeGateway gateway, out FakeStripeGateway fake)
    {
        fake = gateway as FakeStripeGateway ?? null!;
        return options.Value.Simulator && fake is not null;
    }

    private static string FormFieldName(HttpContext http) =>
        http.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.FormFieldName;

    private static string H(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static HtmlResult Html(int status, string html) => new HtmlResult(status, html);

    private static string Layout(string title, string body) =>
        $$"""
        <!doctype html>
        <html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex"><title>{{H(title)}}</title>
        <style>
        body{font:16px/1.5 system-ui,sans-serif;max-width:32rem;margin:2rem auto;padding:0 1rem}
        .banner{background:#fff3cd;border:1px solid #e0b100;padding:.5rem .75rem;border-radius:.4rem;font-weight:600}
        .amount{font-size:1.6rem;font-weight:700}.error{color:#b00020}.ok{color:#116611}
        button{font:inherit;padding:.5rem .9rem;margin:.25rem .25rem .25rem 0;cursor:pointer}
        </style></head><body>
        <p class="banner">Simulador de pago &mdash; no es Stripe. Solo para desarrollo local.</p>
        <h1>{{H(title)}}</h1>
        {{body}}
        </body></html>
        """;

    /// <summary>A small HTML response (UTF-8, never cached).</summary>
    private sealed class HtmlResult(int status, string html) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = status;
            httpContext.Response.ContentType = "text/html; charset=utf-8";
            httpContext.Response.Headers.CacheControl = "no-store";
            await httpContext.Response.WriteAsync(html, Encoding.UTF8, httpContext.RequestAborted);
        }
    }

    /// <summary>303 See Other: the browser follows a POST with a GET (the minimal API <c>Redirect</c> only offers 302/307/308).</summary>
    private sealed class SeeOther(string location) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = StatusCodes.Status303SeeOther;
            httpContext.Response.Headers.Location = location;
            httpContext.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        }
    }
}
