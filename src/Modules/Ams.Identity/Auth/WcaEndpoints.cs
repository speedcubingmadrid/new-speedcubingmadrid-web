using Ams.Competitions.Contracts;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Configuration;
using Ams.Wca;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Auth;

internal sealed record WcaLinkBody(string Password = "", string? ReturnUrl = null);

internal sealed record WcaRedirectResponse(string RedirectUrl);

/// <summary>Whether "Entrar con la WCA" is offered (WCA client configured, or the dev simulator).</summary>
internal sealed record WcaConfigResponse(bool Enabled);

internal sealed record WcaSignupResponse(string FirstName, string LastName, string? WcaId);

/// <summary>WCA status of the signed-in account for "Mi cuenta".</summary>
/// <param name="Linked">A WCA account is linked (the account signs in with the WCA).</param>
/// <param name="ShowNotice">The fixed "Vincular mi cuenta de la WCA / Todavía no he competido" notice is due.</param>
internal sealed record WcaStatusResponse(bool Enabled, bool Linked, string? WcaId, bool HasPassword, bool ShowNotice);

internal sealed class WcaRegisterValidator : AbstractValidator<Contracts.WcaRegisterRequest>
{
    public WcaRegisterValidator()
    {
        RuleFor(x => x.FirstName).PersonName();
        RuleFor(x => x.LastName).PersonName();
        RuleFor(x => x.Email).Email();
    }
}

/// <summary>
/// HTTP side of the WCA account (phase 1): start, callback, sign-up and link. See <see cref="WcaAccountService"/> and
/// <c>docs/technical/identity.md</c> "WCA account".
/// </summary>
internal static partial class WcaEndpoints
{
    public const string StartPath = "/api/auth/wca/start";
    public const string CallbackPath = "/api/auth/wca/callback";

    private const string LoginPage = "/acceder";
    private const string SignupPage = "/registro?wca=1";
    private const string AccountPage = "/cuenta?tab=acceso";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        // Read by every sign-in page: a cheap config read, outside the auth rate limit so a busy network never hides the button.
        endpoints.MapGet("/api/auth/wca", (IOptions<WcaOAuthOptions> options) => TypedResults.Ok(new WcaConfigResponse(options.Value.Enabled)));

        var auth = endpoints.MapGroup("/api/auth/wca")
            .RequireRateLimiting(AuthConstants.PolicyAuthIp)
            .AddEndpointFilter(NoStoreFilter);
        auth.MapGet("/start", Start).ExcludeFromDescription();
        auth.MapGet("/callback", CallbackAsync).ExcludeFromDescription();
        auth.MapGet("/signup", GetSignup);

        var me = endpoints.MapGroup("/api/me/wca")
            .RequireAuthorization()
            .AddEndpointFilter(NoStoreFilter);
        me.MapGet("", GetStatusAsync);
        me.MapPost("/link", LinkAsync).RequireRateLimiting(AuthConstants.PolicyAuthAccount);
        me.MapPut("/not-yet", NotYetAsync);
    }

    private static ValueTask<object?> NoStoreFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return next(context);
    }

    /// <summary><c>GET /api/auth/wca/start?returnUrl=</c>: sign in (or up) with the WCA. 404 while the WCA sign-in is not configured.</summary>
    private static IResult Start(string? returnUrl, HttpContext http, IWcaOAuthClient oauth, IOptions<WcaOAuthOptions> options, IOptions<AppOptions> app, WcaCookies cookies)
    {
        if (!options.Value.Enabled)
        {
            return TypedResults.NotFound();
        }

        var pkce = WcaPkce.Create();
        var flow = cookies.StartFlow(http, WcaFlowMode.Login, pkce.Verifier, ReturnUrl.Sanitize(returnUrl), accountId: null, stamp: null);
        return TypedResults.Redirect(oauth.BuildAuthorizeUrl(RedirectUri(app), flow.State, pkce.Challenge));
    }

    /// <summary>
    /// <c>POST /api/me/wca/link</c> with the current password: answers the WCA URL to open. The callback links the WCA account and
    /// removes the password (the account then signs in only with the WCA).
    /// </summary>
    private static async Task<IResult> LinkAsync(
        WcaLinkBody body,
        HttpContext http,
        IdentityDbContext db,
        CredentialService credentials,
        IWcaOAuthClient oauth,
        IOptions<WcaOAuthOptions> options,
        IOptions<AppOptions> app,
        WcaCookies cookies,
        CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return TypedResults.NotFound();
        }

        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        if (await db.ExternalLogins.AnyAsync(e => e.AccountId == caller.AccountId && e.Provider == WcaAccountService.Provider, ct))
        {
            return AuthEndpoints.Problem(409, WcaErrors.AlreadyLinked, "Tu cuenta ya está vinculada a la WCA.");
        }

        var credential = await db.Credentials.FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        if (body is null || string.IsNullOrEmpty(body.Password) || body.Password.Length > IdentityRules.PasswordMaxLength
            || !await credentials.CheckPasswordAsync(credential, body.Password))
        {
            if (credential.PasswordHash is not null)
            {
                await credentials.RegisterFailureAsync(credential);
            }

            return AuthEndpoints.Problem(400, "invalid_password", "La contraseña no es correcta.");
        }

        var pkce = WcaPkce.Create();
        var flow = cookies.StartFlow(http, WcaFlowMode.Link, pkce.Verifier, ReturnUrl.IsSafe(body.ReturnUrl) ? body.ReturnUrl! : AccountPage, caller.AccountId, credential.SecurityStamp);
        return TypedResults.Ok(new WcaRedirectResponse(oauth.BuildAuthorizeUrl(RedirectUri(app), flow.State, pkce.Challenge)));
    }

    /// <summary><c>GET /api/auth/wca/callback?code=&amp;state=</c> (or <c>?error=</c>): always a redirect to a web page.</summary>
    private static async Task<IResult> CallbackAsync(
        string? code,
        string? state,
        string? error,
        HttpContext http,
        WcaCookies cookies,
        IWcaOAuthClient oauth,
        WcaAccountService accounts,
        IOptions<AppOptions> app,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(WcaEndpoints).FullName!);
        var flow = cookies.TakeFlow(http);
        if (flow is null || string.IsNullOrEmpty(state) || !string.Equals(flow.State, state, StringComparison.Ordinal))
        {
            LogStateRejected(logger);
            return TypedResults.Redirect(ErrorUrl(flow?.Mode ?? WcaFlowMode.Login, WcaErrors.Failed));
        }

        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
        {
            return TypedResults.Redirect(ErrorUrl(flow.Mode, error == "access_denied" ? WcaErrors.Cancelled : WcaErrors.Failed));
        }

        WcaPerson person;
        try
        {
            person = await oauth.GetPersonAsync(code, RedirectUri(app), flow.Verifier, ct);
        }
        catch (WcaOAuthException e)
        {
            LogExchangeFailed(logger, e);
            return TypedResults.Redirect(ErrorUrl(flow.Mode, WcaErrors.Unavailable));
        }

        if (flow.Mode == WcaFlowMode.Link)
        {
            if (!Caller.TryGet(http.User, out var caller) || caller.AccountId != flow.AccountId || flow.Stamp is null)
            {
                return TypedResults.Redirect(ErrorUrl(WcaFlowMode.Link, WcaErrors.SessionChanged));
            }

            var linkError = await accounts.LinkAsync(person, caller, flow.Stamp, ct);
            return TypedResults.Redirect(linkError is null ? WithQuery(flow.ReturnUrl, "wca=linked") : ErrorUrl(WcaFlowMode.Link, linkError));
        }

        var outcome = await accounts.LoginAsync(person, ct);
        switch (outcome.Result)
        {
            case WcaLoginResult.SignedIn:
                return TypedResults.Redirect(flow.ReturnUrl);
            case WcaLoginResult.NeedsSignup:
                cookies.SaveSignup(http, new WcaSignup(person.UserId, person.WcaId, person.Name, person.CountryIso2, flow.ReturnUrl, default));
                return TypedResults.Redirect(SignupPage);
            default:
                return TypedResults.Redirect(ErrorUrl(WcaFlowMode.Login, outcome.Error ?? WcaErrors.Failed));
        }
    }

    /// <summary><c>GET /api/auth/wca/signup</c>: the name and WCA ID of the pending WCA sign-up (prefill of <c>/registro?wca=1</c>), or 404.</summary>
    private static IResult GetSignup(HttpContext http, WcaCookies cookies)
    {
        if (cookies.ReadSignup(http) is not { } signup)
        {
            return AuthEndpoints.Problem(404, WcaErrors.SignupExpired, "Vuelve a entrar con la WCA para crear tu cuenta.");
        }

        var (first, last) = WcaAccountService.SplitName(signup.Name);
        return TypedResults.Ok(new WcaSignupResponse(first, last, signup.WcaId));
    }

    /// <summary><c>GET /api/me/wca</c>: WCA status of the account and whether "Mi cuenta" shows the WCA notice.</summary>
    private static async Task<IResult> GetStatusAsync(HttpContext http, IdentityDbContext db, ICompetitionsApi competitions, IOptions<WcaOAuthOptions> options, TimeProvider time, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == caller.AccountId && a.DeletedAt == null, ct);
        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (account is null || credential is null)
        {
            return TypedResults.Unauthorized();
        }

        var linked = account.WcaUserId is not null;
        var showNotice = false;
        // A linked WCA account without WCA ID needs nothing from the person: the nightly check picks the ID up.
        if (!linked && account.WcaId is null && options.Value.Enabled)
        {
            showNotice = account.WcaNotYetAt is not { } notYet
                || (await competitions.LastMadridCompetitionEndAsync(MadridClock.Today(time), ct) is { } lastEnd
                    && lastEnd >= DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(notYet, MadridClock.Zone).DateTime));
        }

        return TypedResults.Ok(new WcaStatusResponse(options.Value.Enabled, linked, account.WcaId, credential.PasswordHash is not null, showNotice));
    }

    /// <summary><c>PUT /api/me/wca/not-yet</c>: «Todavía no he competido» hides the notice until the next Madrid competition ends.</summary>
    private static async Task<IResult> NotYetAsync(HttpContext http, IdentityDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var updated = await db.Accounts
            .Where(a => a.Id == caller.AccountId && a.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.WcaNotYetAt, time.GetUtcNow()), ct);
        return updated == 0 ? TypedResults.Unauthorized() : TypedResults.NoContent();
    }

    internal static string RedirectUri(IOptions<AppOptions> app) => app.Value.PublicBaseUrl.TrimEnd('/') + CallbackPath;

    private static string ErrorUrl(WcaFlowMode mode, string error) =>
        WithQuery(mode == WcaFlowMode.Link ? AccountPage : LoginPage, "wca_error=" + Uri.EscapeDataString(error));

    private static string WithQuery(string url, string query) => url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;

    [LoggerMessage(Level = LogLevel.Warning, Message = "WCA callback refused: missing, expired or mismatched state")]
    private static partial void LogStateRejected(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "WCA code exchange or /me failed")]
    private static partial void LogExchangeFailed(ILogger logger, Exception exception);
}
