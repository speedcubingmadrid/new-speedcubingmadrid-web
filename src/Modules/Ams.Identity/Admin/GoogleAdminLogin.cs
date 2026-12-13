using System.Globalization;
using System.Security.Claims;
using Ams.Google;
using Ams.Identity.Auth;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Ams.Identity.Admin;

internal sealed record AdminLoginMethodsResponse(bool Google, bool DevLogin);

/// <summary>Who may enter the panel with Google: domain checks on the ID token and roles from the Workspace groups.</summary>
internal sealed class GoogleAdminAccess(IGoogleDirectory directory, IOptions<GoogleOptions> options)
{
    /// <summary>Null when the ID token belongs to a verified account of the Workspace domain, otherwise the rejection code.</summary>
    public string? CheckIdentity(string? email, string? emailVerified, string? hostedDomain)
    {
        var domain = options.Value.HostedDomain.Trim();
        if (string.IsNullOrWhiteSpace(email) || !string.Equals(emailVerified, "true", StringComparison.OrdinalIgnoreCase))
        {
            return GoogleAdminLogin.ErrorEmailUnverified;
        }

        // `hd` is only present for Workspace accounts; the suffix check also rejects aliases of other domains.
        return string.Equals(hostedDomain, domain, StringComparison.OrdinalIgnoreCase)
            && email.EndsWith("@" + domain, StringComparison.OrdinalIgnoreCase)
                ? null
                : GoogleAdminLogin.ErrorWrongDomain;
    }

    /// <summary>Panel roles from the groups (sorted; empty = no access). Throws <see cref="GoogleApiException"/> when Google cannot answer.</summary>
    public async Task<IReadOnlyList<string>> RolesAsync(string email, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var roles = new List<string>();
        if (await directory.IsMemberAsync(settings.BoardGroup, email, cancellationToken))
        {
            roles.Add(AdminAuth.RoleBoard);
        }

        if (await directory.IsMemberAsync(settings.ContentEditorGroup, email, cancellationToken))
        {
            roles.Add(AdminAuth.RoleContentEditor);
        }

        return [.. roles.Order(StringComparer.Ordinal)];
    }
}

/// <summary>
/// Google sign-in for the admin panel (M2.9): OIDC authorization code flow with PKCE against accounts.google.com, scheme
/// <see cref="Scheme"/>. The callback never keeps Google's principal: after the domain and group checks it issues the
/// <c>admin</c> cookie through <see cref="IAdminSignIn"/> and redirects to the panel. See <c>docs/technical/admin-auth.md</c>.
/// </summary>
internal static partial class GoogleAdminLogin
{
    public const string Scheme = "admin-google";
    public const string StartPath = "/api/auth/admin-google";
    public const string CallbackPath = "/api/admin/auth/google/callback";
    public const string MethodsPath = "/api/auth/admin-methods";
    public const string PanelPath = "/admin/";

    public const string ErrorWrongDomain = "wrong_domain";
    public const string ErrorEmailUnverified = "email_unverified";
    public const string ErrorNotAllowed = "not_allowed";
    public const string ErrorUnavailable = "unavailable";
    public const string ErrorFailed = "failed";
    public const string ErrorCancelled = "cancelled";
    public const string ErrorReauthMismatch = "reauth_mismatch";

    // Items of the OIDC state (protected by Data Protection, round-trips through Google).
    private const string ReturnUrlItem = "ams_return";
    private const string ReauthEmailItem = "ams_reauth_email";
    private const string ReauthAbsoluteItem = "ams_reauth_abs";

    /// <summary>A re-authentication must come from a Google sign-in at most this old (ID token <c>auth_time</c>, when Google sends it).</summary>
    private static readonly TimeSpan ReauthMaxAge = TimeSpan.FromMinutes(5);

    private const string PlaceholderClientId = "not-configured";

    public static AuthenticationBuilder AddGoogleAdminLogin(this AuthenticationBuilder builder)
    {
        builder.AddOpenIdConnect(Scheme, options =>
        {
            options.Authority = "https://accounts.google.com";
            options.CallbackPath = CallbackPath;
            options.ResponseType = OpenIdConnectResponseType.Code;
            // Query instead of form_post: the callback is a plain top-level GET, so SameSite=Lax correlation cookies arrive.
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.UsePkce = true;
            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("email");
            options.Scope.Add("profile");
            options.MapInboundClaims = false;
            options.SaveTokens = false;
            options.GetClaimsFromUserInfoEndpoint = false;
            options.DisableTelemetry = true;
            // Never used: the callback answers itself (HandleResponse) after issuing the admin cookie.
            options.SignInScheme = AdminAuth.Scheme;
            options.TokenValidationParameters.ValidIssuers = ["https://accounts.google.com", "accounts.google.com"];
            options.TokenValidationParameters.NameClaimType = "name";
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
            options.NonceCookie.SameSite = SameSiteMode.Lax;
            options.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Events = new OpenIdConnectEvents
            {
                OnRedirectToIdentityProvider = OnRedirectToIdentityProvider,
                OnTokenValidated = OnTokenValidatedAsync,
                OnAccessDenied = ctx =>
                {
                    ctx.HandleResponse();
                    ctx.Response.Redirect(ErrorUrl(ErrorCancelled));
                    return Task.CompletedTask;
                },
                OnRemoteFailure = ctx =>
                {
                    LogCallbackFailed(Logger(ctx.HttpContext), ctx.Failure);
                    ctx.HandleResponse();
                    ctx.Response.Redirect(ErrorUrl(ErrorFailed));
                    return Task.CompletedTask;
                },
            };
        });

        // Client id and secret are read late (options), so a host without Google settings still starts; the start endpoint
        // then answers 404 and the placeholder is never sent anywhere.
        builder.Services.AddOptions<OpenIdConnectOptions>(Scheme).Configure<IOptions<GoogleOptions>>((options, google) =>
        {
            options.ClientId = string.IsNullOrWhiteSpace(google.Value.ClientId) ? PlaceholderClientId : google.Value.ClientId;
            options.ClientSecret = google.Value.ClientSecret;
        });
        return builder;
    }

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(MethodsPath, (IOptions<GoogleOptions> google, IOptions<AdminAuthOptions> admin) =>
                TypedResults.Ok(new AdminLoginMethodsResponse(google.Value.AdminLoginEnabled, admin.Value.DevLogin)))
            .AllowAnonymous();

        endpoints.MapGet(StartPath, StartAsync)
            .AllowAnonymous()
            .RequireRateLimiting(AuthConstants.PolicyAuthIp)
            .ExcludeFromDescription();
    }

    /// <summary>
    /// <c>GET /api/auth/admin-google?returnUrl=/admin/...&amp;reauth=1</c>: redirects to Google. With <c>reauth=1</c> and a live
    /// admin session, the e-mail and the absolute expiry travel in the protected state so the callback can confirm the same person.
    /// </summary>
    private static async Task<IResult> StartAsync(HttpContext http, string? returnUrl, string? reauth, IOptions<GoogleOptions> google)
    {
        if (!google.Value.AdminLoginEnabled)
        {
            return TypedResults.NotFound();
        }

        var properties = new AuthenticationProperties { RedirectUri = SafeReturnUrl(returnUrl) };
        properties.Items[ReturnUrlItem] = properties.RedirectUri;
        if (reauth == "1")
        {
            var current = await http.AuthenticateAsync(AdminAuth.Scheme);
            if (current.Succeeded && current.Principal.FindFirstValue(AdminAuth.ClaimEmail) is { Length: > 0 } email)
            {
                properties.Items[ReauthEmailItem] = email;
                if (current.Properties?.Items.TryGetValue(AdminSessionRules.AbsoluteExpiryItem, out var absolute) == true && absolute is not null)
                {
                    properties.Items[ReauthAbsoluteItem] = absolute;
                }
            }
        }

        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Challenge(properties, [Scheme]);
    }

    private static Task OnRedirectToIdentityProvider(RedirectContext context)
    {
        var google = context.HttpContext.RequestServices.GetRequiredService<IOptions<GoogleOptions>>().Value;
        // Google shows only accounts of the domain (a hint; the callback still checks the hd claim).
        context.ProtocolMessage.SetParameter("hd", google.HostedDomain);
        if (context.Properties.Items.TryGetValue(ReauthEmailItem, out var email) && email is not null)
        {
            context.ProtocolMessage.MaxAge = "0";
            context.ProtocolMessage.LoginHint = email;
        }
        else
        {
            context.ProtocolMessage.Prompt = "select_account";
        }

        return Task.CompletedTask;
    }

    private static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var ct = http.RequestAborted;
        var principal = context.Principal!;
        var items = context.Properties?.Items ?? new Dictionary<string, string?>();
        var returnUrl = SafeReturnUrl(items.TryGetValue(ReturnUrlItem, out var r) ? r : null);
        context.HandleResponse();

        var access = services.GetRequiredService<GoogleAdminAccess>();
        var email = principal.FindFirstValue("email")?.Trim().ToLowerInvariant();
        var rejection = access.CheckIdentity(email, principal.FindFirstValue("email_verified"), principal.FindFirstValue("hd"));
        IReadOnlyList<string> roles = [];
        if (rejection is null)
        {
            try
            {
                roles = await access.RolesAsync(email!, ct);
                if (roles.Count == 0)
                {
                    rejection = ErrorNotAllowed;
                }
            }
            catch (GoogleApiException e)
            {
                LogGroupCheckFailed(Logger(http), e);
                context.Response.Redirect(ErrorUrl(ErrorUnavailable));
                return;
            }
        }

        if (rejection is not null)
        {
            LogRefused(Logger(http), rejection);
            await services.GetRequiredService<IAuditLog>().RecordAsync(SecurityAuditActions.AdminLoginRejected, "admin", null, new { reason = rejection }, ct);
            context.Response.Redirect(ErrorUrl(rejection));
            return;
        }

        var options = new AdminSignInOptions(AdminLoginMethods.Google);
        if (items.TryGetValue(ReauthEmailItem, out var reauthEmail) && reauthEmail is not null)
        {
            // Same person as the session being confirmed, and a sign-in Google just performed.
            if (!string.Equals(reauthEmail, email, StringComparison.Ordinal) || !IsFresh(principal, services.GetRequiredService<TimeProvider>().GetUtcNow()))
            {
                LogReauthRefused(Logger(http));
                context.Response.Redirect(ErrorUrl(ErrorReauthMismatch));
                return;
            }

            var keep = items.TryGetValue(ReauthAbsoluteItem, out var raw)
                && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var absolute)
                    ? absolute
                    : (DateTimeOffset?)null;
            options = options with { AbsoluteExpiry = keep, Reauthentication = true };
        }

        var name = principal.FindFirstValue("name") is { Length: > 0 } n ? n : email!;
        await services.GetRequiredService<IAdminSignIn>().SignInAsync(http, email!, name.Length > 100 ? name[..100] : name, roles, options, ct);
        http.Response.Headers.CacheControl = "no-store";
        context.Response.Redirect(returnUrl);
    }

    /// <summary>
    /// <c>auth_time</c> (seconds since epoch) no older than <see cref="ReauthMaxAge"/>. Google sends it when <c>max_age</c> is
    /// requested; if it is missing the request's <c>max_age=0</c> is trusted.
    /// </summary>
    private static bool IsFresh(ClaimsPrincipal principal, DateTimeOffset now) =>
        principal.FindFirstValue("auth_time") is not { } raw
        || (long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && now - DateTimeOffset.FromUnixTimeSeconds(seconds) <= ReauthMaxAge);

    /// <summary>
    /// Called by the admin cookie validation for Google sessions: re-reads the groups once <see cref="AdminSessionRules.GroupRecheck"/>
    /// has passed. Different roles (removed from a group, or moved between groups) end the session; the admin signs in again.
    /// </summary>
    internal static async Task RecheckGroupsAsync(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var checkedAt = context.Properties.Items.TryGetValue(AdminSessionRules.GroupsCheckedItem, out var raw)
            && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? at
                : DateTimeOffset.MinValue;
        if (now - checkedAt < AdminSessionRules.GroupRecheck || context.Principal is not { } principal)
        {
            return;
        }

        var email = principal.FindFirstValue(AdminAuth.ClaimEmail) ?? string.Empty;
        IReadOnlyList<string> roles;
        try
        {
            roles = await services.GetRequiredService<GoogleAdminAccess>().RolesAsync(email, http.RequestAborted);
        }
        catch (GoogleApiException e)
        {
            if (now - checkedAt < AdminSessionRules.GroupRecheckGrace)
            {
                LogRecheckFailed(Logger(http), e);
                return;
            }

            await EndSessionAsync(context, "google_unavailable");
            return;
        }

        var current = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct().Order(StringComparer.Ordinal);
        if (!roles.SequenceEqual(current))
        {
            await EndSessionAsync(context, roles.Count == 0 ? "removed_from_groups" : "roles_changed");
            return;
        }

        context.Properties.Items[AdminSessionRules.GroupsCheckedItem] = now.ToString("O", CultureInfo.InvariantCulture);
        context.ShouldRenew = true;
    }

    private static async Task EndSessionAsync(CookieValidatePrincipalContext context, string reason)
    {
        var http = context.HttpContext;
        LogSessionEnded(Logger(http), reason);
        var anonymous = http.User;
        http.User = context.Principal!; // the audit row names the admin whose access ended
        try
        {
            await http.RequestServices.GetRequiredService<IAuditLog>().RecordAsync(SecurityAuditActions.AdminAccessRevoked, "admin", null, new { reason }, http.RequestAborted);
        }
        finally
        {
            http.User = anonymous;
        }

        context.RejectPrincipal();
        await http.SignOutAsync(AdminAuth.Scheme);
    }

    /// <summary>A panel path (<c>/admin</c> or below) or <see cref="PanelPath"/>: never an absolute or protocol-relative URL.</summary>
    internal static string SafeReturnUrl(string? url) =>
        url is { Length: > 0 and <= 500 }
        && (url == "/admin" || url.StartsWith(PanelPath, StringComparison.Ordinal))
        && !url.Contains("//", StringComparison.Ordinal)
        && !url.Contains('\\', StringComparison.Ordinal)
        && !url.Any(char.IsControl)
            ? url
            : PanelPath;

    private static string ErrorUrl(string code) => PanelPath + "?login_error=" + code;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google admin sign-in failed at the callback")]
    private static partial void LogCallbackFailed(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Google admin sign-in: group check failed")]
    private static partial void LogGroupCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google admin sign-in refused: {Reason}")]
    private static partial void LogRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google admin re-authentication refused: different account or stale sign-in")]
    private static partial void LogReauthRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google admin group re-check failed; session kept until the grace period ends")]
    private static partial void LogRecheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google admin session ended by the group re-check: {Reason}")]
    private static partial void LogSessionEnded(ILogger logger, string reason);

    private static ILogger Logger(HttpContext http) =>
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GoogleAdminLogin).FullName!);
}
