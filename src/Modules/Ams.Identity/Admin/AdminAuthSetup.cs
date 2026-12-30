using Ams.Google;
using Ams.SharedKernel.Configuration;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Identity.Admin;

/// <summary>Section <c>AdminAuth</c>.</summary>
internal sealed class AdminAuthOptions
{
    public const string SectionName = "AdminAuth";

    /// <summary>
    /// Local development only (<c>AdminAuth__DevLogin=true</c>): enables <c>/api/dev/admin-login</c>, a form that signs in any
    /// e-mail with a chosen role (no Google needed). Refused at start-up when <c>App:Mode=Production</c>.
    /// </summary>
    public bool DevLogin { get; set; }

    /// <summary>How long after the last (re-)authentication sensitive actions (<c>recent_auth</c> policy) stay allowed.</summary>
    public int RecentAuthMinutes { get; set; } = 15;
}

/// <summary>Timing of the admin session (sliding idle window plus an absolute cap).</summary>
internal static class AdminSessionRules
{
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan Absolute = TimeSpan.FromHours(8);

    /// <summary>Key in <c>AuthenticationProperties.Items</c> with the absolute expiry (round-trip format); survives sliding renewals.</summary>
    public const string AbsoluteExpiryItem = "abs_exp";

    /// <summary>
    /// Key in <c>AuthenticationProperties.Items</c> with the instant of the last (re-)authentication (round-trip format). It is a
    /// property and not a claim on purpose: antiforgery tokens are bound to the claims, and a re-authentication must not
    /// invalidate the CSRF token the panel already holds.
    /// </summary>
    public const string AuthTimeItem = "auth_time";

    /// <summary>Key in <c>AuthenticationProperties.Items</c> with the sign-in method (<see cref="AdminLoginMethods"/>).</summary>
    public const string MethodItem = "method";

    /// <summary>Key in <c>AuthenticationProperties.Items</c> with the instant of the last successful Google group check (Google sessions only).</summary>
    public const string GroupsCheckedItem = "groups_at";

    /// <summary>Google sessions re-check the Workspace groups this often (on the next request after it elapses).</summary>
    public static readonly TimeSpan GroupRecheck = TimeSpan.FromHours(1);

    /// <summary>If Google cannot answer, the session survives until the last successful check is this old, then ends (fail closed).</summary>
    public static readonly TimeSpan GroupRecheckGrace = TimeSpan.FromHours(2);
}

/// <summary>The separate <c>admin</c> cookie scheme, its policies, the sign-in seam and the Google OIDC scheme (M2.9).</summary>
internal static class AdminAuthSetup
{
    public static IServiceCollection AddAdminAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<AdminAuthOptions>()
            .Bind(configuration.GetSection(AdminAuthOptions.SectionName))
            .Validate(
                o => !o.DevLogin || ReadMode(configuration) != AppMode.Production,
                "AdminAuth:DevLogin must not be enabled when App:Mode is Production.")
            .Validate(o => o.RecentAuthMinutes is >= 1 and <= 480, "AdminAuth:RecentAuthMinutes must be between 1 and 480.")
            .ValidateOnStart();

        services.AddSingleton<IAuthorizationHandler, RecentAuthHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ReauthResultHandler>();
        services.AddScoped<IAdminSignIn, AdminSignIn>();
        services.AddGoogleIntegration(configuration);
        services.AddScoped<GoogleAdminAccess>();
        services.AddScoped<AdminPeopleService>();
        services.AddScoped<AdminPendingsService>();
        services.AddScoped<AccountRoleService>();
        services.AddScoped<AccountSecurityService>();
        services.AddSingleton<FluentValidation.IValidator<SecurityActionBody>, SecurityActionValidator>();
        services.AddSingleton<FluentValidation.IValidator<AddGuardianshipBody>, AddGuardianshipValidator>();
        services.AddSingleton<FluentValidation.IValidator<ResetTwoFactorBody>, ResetTwoFactorValidator>();
        services.AddSingleton<FluentValidation.IValidator<UpdatePersonBody>, UpdatePersonValidator>();
        services.AddSingleton<FluentValidation.IValidator<RevealPersonBody>, RevealPersonValidator>();
        services.AddSingleton<FluentValidation.IValidator<UpdateRolesBody>, UpdateRolesValidator>();

        services.AddAuthentication()
            .AddCookie(AdminAuth.Scheme, options =>
            {
                options.Cookie.Name = AdminAuth.CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.Path = "/";
                options.ExpireTimeSpan = AdminSessionRules.Idle;
                options.SlidingExpiration = true;
                options.Events.OnValidatePrincipal = ValidateAbsoluteExpiryAsync;
                options.Events.OnRedirectToLogin = ctx =>
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = ctx =>
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            })
            .AddGoogleAdminLogin();

        services.AddAuthorizationBuilder()
            .AddPolicy(AdminAuth.PolicyBoard, p => p
                .AddAuthenticationSchemes(AdminAuth.Scheme)
                .RequireAuthenticatedUser()
                .RequireRole(AdminAuth.RoleBoard))
            .AddPolicy(AdminAuth.PolicyContentEditor, p => p
                .AddAuthenticationSchemes(AdminAuth.Scheme)
                .RequireAuthenticatedUser()
                .RequireRole(AdminAuth.RoleContentEditor, AdminAuth.RoleBoard))
            .AddPolicy(AdminAuth.PolicyRecentAuth, p => p
                .AddAuthenticationSchemes(AdminAuth.Scheme)
                .RequireAuthenticatedUser()
                .RequireRole(AdminAuth.RoleBoard)
                .AddRequirements(new RecentAuthRequirement()));
        return services;
    }

    /// <summary>Instant of the last (re-)authentication stored in the ticket, or null (old cookies, missing item).</summary>
    internal static DateTimeOffset? ReadAuthTime(AuthenticationProperties? properties) =>
        properties is not null
        && properties.Items.TryGetValue(AdminSessionRules.AuthTimeItem, out var raw)
        && DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
            ? at
            : null;

    private static async Task ValidateAbsoluteExpiryAsync(CookieValidatePrincipalContext context)
    {
        var time = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
        if (context.Properties.Items.TryGetValue(AdminSessionRules.AbsoluteExpiryItem, out var raw)
            && DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var absolute)
            && time.GetUtcNow() < absolute)
        {
            if (context.Properties.Items.TryGetValue(AdminSessionRules.MethodItem, out var method) && method == AdminLoginMethods.Google)
            {
                await GoogleAdminLogin.RecheckGroupsAsync(context);
            }

            return;
        }

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(AdminAuth.Scheme);
    }

    private static AppMode ReadMode(IConfiguration configuration)
    {
        var options = new AppOptions();
        configuration.GetSection(AppOptions.SectionName).Bind(options);
        return options.Mode;
    }

    /// <summary><c>Cache-Control: no-store</c> on every <c>/api/admin</c> response, including 401/403.</summary>
    public static IApplicationBuilder UseAdminNoStore(this IApplicationBuilder app) =>
        app.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/api/admin", StringComparison.OrdinalIgnoreCase))
            {
                http.Response.OnStarting(() =>
                {
                    http.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
            }

            await next();
        });
}

/// <summary>Who signs in. The e-mail is the admin's identity in audit rows.</summary>
internal interface IAdminSignIn
{
    /// <summary>
    /// Issues the <c>admin</c> cookie. Called by the dev login form and by the Google OIDC callback (after the domain and
    /// group checks of <see cref="GoogleAdminAccess"/>).
    /// </summary>
    Task SignInAsync(HttpContext http, string email, string name, IReadOnlyCollection<string> roles, AdminSignInOptions options, CancellationToken cancellationToken = default);

    /// <summary>
    /// Refreshes <c>auth_time</c> of the current admin session (same claims, same absolute expiry; the cookie is re-issued).
    /// This is what <c>POST /api/admin/reauth</c> does with the dev login. Google sessions get a redirect URL instead (OIDC with
    /// <c>max_age=0</c>) and the callback signs in again keeping the absolute expiry.
    /// </summary>
    Task RefreshAuthTimeAsync(HttpContext http, CancellationToken cancellationToken = default);
}

/// <summary>The admin authenticated within <c>AdminAuth:RecentAuthMinutes</c>.</summary>
internal sealed class RecentAuthRequirement : IAuthorizationRequirement;

internal sealed class RecentAuthHandler(TimeProvider time, IOptions<AdminAuthOptions> options) : AuthorizationHandler<RecentAuthRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, RecentAuthRequirement requirement)
    {
        if (context.Resource is not HttpContext http)
        {
            return;
        }

        var auth = await http.AuthenticateAsync(AdminAuth.Scheme);
        if (AdminAuthSetup.ReadAuthTime(auth.Properties) is { } at
            && time.GetUtcNow() - at <= TimeSpan.FromMinutes(options.Value.RecentAuthMinutes))
        {
            context.Succeed(requirement);
        }
    }
}

/// <summary>
/// Turns a failure caused only by <see cref="RecentAuthRequirement"/> into a 403 ProblemDetails with
/// <c>code=reauth_required</c> (the panel asks the admin to confirm and retries); everything else keeps the default behaviour.
/// </summary>
internal sealed class ReauthResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure is { FailedRequirements: var failed }
            && failed.All(r => r is RecentAuthRequirement))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new Dictionary<string, object?>
                {
                    ["type"] = "about:blank",
                    ["title"] = "Confirma que sigues siendo tú para continuar.",
                    ["status"] = StatusCodes.Status403Forbidden,
                    ["code"] = AdminAuth.ReauthRequiredCode,
                },
                options: null,
                contentType: "application/problem+json",
                cancellationToken: context.RequestAborted);
            return;
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
