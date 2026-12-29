using System.Globalization;
using System.Net;
using System.Text;
using Ams.SharedKernel.Configuration;
using Ams.Wca;
using Ams.Wca.Testing;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Auth;

/// <summary>
/// Local-development WCA simulator (<c>Wca:OAuth:Simulator=true</c>): a fake WCA consent page under <c>/api/dev/wca</c> where
/// the developer types the WCA person to sign in as. It issues a one-time code through <see cref="FakeWcaOAuthClient"/> and
/// sends the browser to our callback, so the whole flow (start, callback, sign-up, link) runs without WCA credentials.
/// 404 unless the simulator is on; the simulator itself is refused at start-up when <c>App:Mode=Production</c>.
/// Only our own callback is accepted as redirect, so it cannot be used as an open redirect. The forms are GET (nothing is
/// changed on our side until the callback, which checks the <c>state</c> cookie).
/// </summary>
internal static class WcaSimulatorEndpoints
{
    public const string BasePath = "/api/dev/wca";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(BasePath).AllowAnonymous().ExcludeFromDescription();
        group.MapGet("/authorize", AuthorizePage);
        group.MapGet("/approve", Approve);
    }

    private static IResult AuthorizePage(string? redirect_uri, string? state, string? code_challenge, IOptions<WcaOAuthOptions> options, IOptions<AppOptions> app)
    {
        if (!options.Value.Simulator)
        {
            return TypedResults.NotFound();
        }

        if (redirect_uri != WcaEndpoints.RedirectUri(app) || string.IsNullOrEmpty(state) || string.IsNullOrEmpty(code_challenge))
        {
            return Html(StatusCodes.Status400BadRequest, Layout("Petición no válida", "<p>Faltan parámetros o la dirección de vuelta no es la de esta web.</p>"));
        }

        var cancel = redirect_uri + "?error=access_denied&state=" + Uri.EscapeDataString(state);
        var body = $"""
            <p>Elige la persona de la WCA con la que entrar. Deja el WCA ID vacío para alguien que todavía no ha competido.</p>
            <form method="get" action="{BasePath}/approve">
            <input type="hidden" name="state" value="{H(state)}"><input type="hidden" name="code_challenge" value="{H(code_challenge)}">
            <p><label>Número de usuario de la WCA<br><input name="user_id" value="12345" inputmode="numeric" required></label></p>
            <p><label>WCA ID<br><input name="wca_id" value="2015GARC01"></label></p>
            <p><label>Nombre<br><input name="name" value="Lucía García López" required></label></p>
            <p><label>País (ISO, 2 letras)<br><input name="country" value="ES"></label></p>
            <p><button type="submit">Autorizar</button> <a href="{H(cancel)}">Cancelar</a></p>
            </form>
            """;
        return Html(StatusCodes.Status200OK, Layout("Simulador de la WCA", body));
    }

    private static IResult Approve(
        string? state,
        string? code_challenge,
        string? user_id,
        string? wca_id,
        string? name,
        string? country,
        IOptions<WcaOAuthOptions> options,
        IOptions<AppOptions> app,
        IWcaOAuthClient oauth)
    {
        if (!options.Value.Simulator || oauth is not FakeWcaOAuthClient fake)
        {
            return TypedResults.NotFound();
        }

        if (string.IsNullOrEmpty(state) || string.IsNullOrEmpty(code_challenge)
            || !int.TryParse(user_id, NumberStyles.None, CultureInfo.InvariantCulture, out var userId) || userId <= 0
            || string.IsNullOrWhiteSpace(name))
        {
            return Html(StatusCodes.Status400BadRequest, Layout("Petición no válida", "<p>Revisa el número de usuario y el nombre.</p>"));
        }

        var iso = country?.Trim().ToUpperInvariant();
        var person = new WcaPerson(
            userId,
            WcaIds.Normalize(wca_id),
            name.Trim(),
            iso is { Length: 2 } && iso.All(char.IsAsciiLetterUpper) ? iso : null);
        var redirect = WcaEndpoints.RedirectUri(app);
        var code = fake.IssueCode(person, code_challenge, redirect);
        return TypedResults.Redirect(redirect + "?code=" + Uri.EscapeDataString(code) + "&state=" + Uri.EscapeDataString(state));
    }

    private static string H(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static HtmlResult Html(int status, string html) => new(status, html);

    private static string Layout(string title, string body) =>
        $$"""
        <!doctype html>
        <html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex"><title>{{H(title)}}</title>
        <style>
        body{font:16px/1.5 system-ui,sans-serif;max-width:32rem;margin:2rem auto;padding:0 1rem}
        .banner{background:#fff3cd;border:1px solid #e0b100;padding:.5rem .75rem;border-radius:.4rem;font-weight:600}
        input{font:inherit;width:100%;padding:.3rem}button{font:inherit;padding:.5rem .9rem;cursor:pointer}
        </style></head><body>
        <p class="banner">Simulador &mdash; no es la WCA. Solo para desarrollo local.</p>
        <h1>{{H(title)}}</h1>
        {{body}}
        </body></html>
        """;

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
}
