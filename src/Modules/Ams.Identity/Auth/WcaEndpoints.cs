using Ams.Competitions.Contracts;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Configuration;
using Ams.SharedKernel.Security;
using Ams.Wca;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Auth;

internal sealed record WcaLinkBody(string Password = "", string? ReturnUrl = null);

internal sealed record WcaRedirectResponse(string RedirectUrl);

/// <summary>Whether "Entrar con la WCA" is offered (WCA client configured, or the dev simulator).</summary>
internal sealed record WcaConfigResponse(bool Enabled);

internal sealed record WcaSignupResponse(string FirstName, string LastName, string? WcaId);

/// <summary>The WCA account brought back from the WCA, waiting for "Sí, es mi cuenta" in "Mi cuenta".</summary>
internal sealed record WcaPendingLinkResponse(string Name, string? WcaId, int WcaUserId);

internal sealed record WcaUnlinkBody(string NewPassword = "");

internal sealed class WcaUnlinkValidator : AbstractValidator<WcaUnlinkBody>
{
    public WcaUnlinkValidator() => RuleFor(x => x.NewPassword).Password();
}

/// <summary>WCA status of the signed-in account for "Mi cuenta".</summary>
/// <param name="Linked">A WCA account is linked (the account signs in with the WCA).</param>
/// <param name="ShowNotice">The fixed "Vincular mi cuenta de la WCA / Todavía no he competido" notice is due.</param>
/// <param name="WcaName">Name on the linked WCA account (null when not linked, or linked before the name was kept).</param>
/// <param name="WcaUserId">WCA user number of the linked account.</param>
/// <param name="CanUnlink">Linked and the account had e-mail + password before the link (a WCA sign-up cannot be unlinked).</param>
internal sealed record WcaStatusResponse(bool Enabled, bool Linked, string? WcaId, bool HasPassword, bool ShowNotice, string? WcaName = null, int? WcaUserId = null, bool CanUnlink = false);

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
            .RequireOwnAccount()
            .AddEndpointFilter(NoStoreFilter);
        me.MapGet("", GetStatusAsync);
        me.MapPost("/link", LinkAsync).RequireRateLimiting(AuthConstants.PolicyAuthAccount);
        me.MapGet("/link/pending", GetPendingLink);
        me.MapPost("/link/confirm", ConfirmLinkAsync).RequireRateLimiting(AuthConstants.PolicyAuthAccount);
        me.MapDelete("/link/pending", CancelPendingLink);
        me.MapPost("/unlink", UnlinkAsync)
            .AddEndpointFilter<ValidationFilter<WcaUnlinkBody>>()
            .RequireRateLimiting(AuthConstants.PolicyAuthAccount);
        me.MapPut("/not-yet", NotYetAsync);
    }

    internal static ValueTask<object?> NoStoreFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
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
    /// <c>POST /api/me/wca/link</c> with the current password: answers the WCA URL to open. The callback keeps the WCA account it
    /// gets back as pending and sends the browser to "Mi cuenta"; <c>POST /link/confirm</c> links it and removes the password (the
    /// account then signs in only with the WCA).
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
        // The confirmation lives in Mi cuenta → Acceso, so a link always comes back there (body.ReturnUrl is ignored).
        var flow = cookies.StartFlow(http, WcaFlowMode.Link, pkce.Verifier, AccountPage, caller.AccountId, credential.SecurityStamp);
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

            // Not linked yet: the person first sees whose WCA account came back (the browser may be signed in to another one).
            cookies.SavePendingLink(http, new WcaPendingLink(caller.AccountId, flow.Stamp, person.UserId, person.WcaId, person.Name, person.CountryIso2, default));
            return TypedResults.Redirect(WithQuery(AccountPage, "wca=confirm"));
        }

        if (flow.Mode == WcaFlowMode.LinkWard)
        {
            // The guardian must still be acting on the same child (the acting state is re-checked on every request).
            if (!Caller.TryGet(http.User, out var caller) || caller.ActingAs is not { } ward || ward != flow.AccountId || flow.Stamp is null)
            {
                return TypedResults.Redirect(ErrorUrl(WcaFlowMode.LinkWard, WcaErrors.SessionChanged));
            }

            cookies.SavePendingLink(http, new WcaPendingLink(ward, flow.Stamp, person.UserId, person.WcaId, person.Name, person.CountryIso2, default));
            return TypedResults.Redirect(WithQuery(WcaWardEndpoints.WardPage, "wca=confirm"));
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

    /// <summary><c>GET /api/me/wca/link/pending</c>: the WCA account waiting for confirmation, or 404 <c>wca_link_expired</c>.</summary>
    private static IResult GetPendingLink(HttpContext http, WcaCookies cookies)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        return cookies.ReadPendingLink(http, caller.AccountId) is { } link
            ? TypedResults.Ok(new WcaPendingLinkResponse(link.Name, link.WcaId, link.UserId))
            : LinkExpired();
    }

    /// <summary>
    /// <c>POST /api/me/wca/link/confirm</c>: "Sí, es mi cuenta". Links the pending WCA account (see <see cref="WcaAccountService.LinkAsync"/>).
    /// 204, 404 <c>wca_link_expired</c> or 409 with the WCA error code.
    /// </summary>
    private static async Task<IResult> ConfirmLinkAsync(HttpContext http, WcaCookies cookies, WcaAccountService accounts, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        if (cookies.ReadPendingLink(http, caller.AccountId) is not { } link)
        {
            return LinkExpired();
        }

        WcaCookies.DeletePendingLink(http);
        var error = await accounts.LinkAsync(link.Person, caller, link.Stamp, ct);
        return error is null ? TypedResults.NoContent() : AuthEndpoints.Problem(409, error, "No se ha podido vincular la cuenta de la WCA.");
    }

    /// <summary><c>DELETE /api/me/wca/link/pending</c>: "No es mi cuenta". Forgets the pending WCA account.</summary>
    private static NoContent CancelPendingLink(HttpContext http)
    {
        WcaCookies.DeletePendingLink(http);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// <c>POST /api/me/wca/unlink {newPassword}</c>: unlinks the WCA account and signs in with e-mail and the new password from then
    /// on. Only for accounts that had a password before the link (409 <c>wca_unlink_not_allowed</c>).
    /// </summary>
    private static async Task<IResult> UnlinkAsync(WcaUnlinkBody body, HttpContext http, CredentialService credentials, WcaAccountService accounts, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var passwordErrors = await credentials.ValidatePasswordAsync(body.NewPassword);
        if (passwordErrors.Length > 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = passwordErrors });
        }

        var error = await accounts.UnlinkAsync(caller, body.NewPassword, ct);
        return error switch
        {
            null => TypedResults.NoContent(),
            WcaErrors.UnlinkNotAllowed => AuthEndpoints.Problem(409, error, "Tu cuenta se creó con la WCA: no tiene correo y contraseña a los que volver."),
            WcaErrors.SessionChanged => TypedResults.Unauthorized(),
            _ => AuthEndpoints.Problem(409, error, "Tu cuenta no está vinculada a la WCA."),
        };
    }

    internal static IResult LinkExpired() =>
        AuthEndpoints.Problem(404, WcaErrors.LinkExpired, "Han pasado más de 10 minutos. Vuelve a vincular tu cuenta de la WCA.");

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

        var login = await db.ExternalLogins.AsNoTracking()
            .FirstOrDefaultAsync(e => e.AccountId == account.Id && e.Provider == WcaAccountService.Provider, ct);
        var linked = login is not null;
        var showNotice = false;
        // A linked WCA account without WCA ID needs nothing from the person: the nightly check picks the ID up.
        if (!linked && account.WcaId is null && options.Value.Enabled)
        {
            showNotice = account.WcaNotYetAt is not { } notYet
                || (await competitions.LastMadridCompetitionEndAsync(MadridClock.Today(time), ct) is { } lastEnd
                    && lastEnd >= DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(notYet, MadridClock.Zone).DateTime));
        }

        return TypedResults.Ok(new WcaStatusResponse(
            options.Value.Enabled,
            linked,
            account.WcaId,
            credential.PasswordHash is not null,
            showNotice,
            linked ? account.WcaName : null,
            linked ? account.WcaUserId : null,
            login?.HadPassword == true));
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

    internal static string ErrorUrl(WcaFlowMode mode, string error) =>
        WithQuery(
            mode switch { WcaFlowMode.Link => AccountPage, WcaFlowMode.LinkWard => WcaWardEndpoints.WardPage, _ => LoginPage },
            "wca_error=" + Uri.EscapeDataString(error));

    internal static string WithQuery(string url, string query) => url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;

    [LoggerMessage(Level = LogLevel.Warning, Message = "WCA callback refused: missing, expired or mismatched state")]
    private static partial void LogStateRejected(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "WCA code exchange or /me failed")]
    private static partial void LogExchangeFailed(ILogger logger, Exception exception);
}
