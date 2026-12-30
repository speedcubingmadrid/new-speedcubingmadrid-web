using System.Threading.RateLimiting;
using Ams.Identity.Admin;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Security;
using Ams.Wca;
using FluentValidation;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Auth;

/// <summary>Cookie authentication, antiforgery, rate limiting and the services behind the auth endpoints.</summary>
internal static class AuthSetup
{
    public static IServiceCollection AddIdentityAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddAltcha(configuration);
        services.AddOptions<IdentityRateLimitOptions>().Bind(configuration.GetSection(IdentityRateLimitOptions.SectionName));

        services.AddScoped<ISessionService, SessionService>();
        services.AddScoped<EmailTokenService>();
        services.AddScoped<AccountDeactivationService>();
        services.AddScoped<CredentialService>();
        services.AddScoped<SignInService>();
        services.AddScoped<TwoFactorService>();
        services.AddSingleton<LoginTicketService>();
        services.AddScoped<RegistrationService>();
        services.AddScoped<Contracts.IIdentityApi>(sp => sp.GetRequiredService<RegistrationService>());
        services.AddSingleton<AuthLinks>();
        services.AddSingleton<LoginFailureTracker>();
        services.AddSingleton<IdentityMailer>();
        services.AddHostedService(sp => sp.GetRequiredService<IdentityMailer>());
        services.AddSingleton<IValidator<Contracts.RegisterAccountRequest>, RegisterAccountValidator>();
        services.AddSingleton<IValidator<ForgotPasswordBody>, ForgotPasswordValidator>();
        services.AddSingleton<IValidator<ResetPasswordBody>, ResetPasswordValidator>();
        services.AddSingleton<IValidator<TokenBody>, TokenValidator>();
        services.AddSingleton<IValidator<UpdateAccountBody>, UpdateAccountValidator>();
        services.AddSingleton<IValidator<ChangeEmailBody>, ChangeEmailValidator>();
        services.AddSingleton<IValidator<ChangePasswordBody>, ChangePasswordValidator>();
        services.AddSingleton<IValidator<WcaUnlinkBody>, WcaUnlinkValidator>();
        services.AddScoped<Guardians.GuardianshipService>();
        services.AddSingleton<IValidator<Guardians.CreateWardBody>, Guardians.CreateWardValidator>();
        services.AddSingleton<IValidator<Guardians.EmailBody>, Guardians.EmailBodyValidator>();
        services.AddSingleton<IValidator<Guardians.OwnAccessBody>, Guardians.OwnAccessValidator>();
        services.AddSingleton<IValidator<TwoFactorLoginBody>, TwoFactorLoginValidator>();
        services.AddSingleton<IValidator<TwoFactorPasswordBody>, TwoFactorPasswordValidator>();
        services.AddSingleton<IValidator<TwoFactorConfirmBody>, TwoFactorConfirmValidator>();
        services.AddSingleton<IValidator<TwoFactorDisableBody>, TwoFactorDisableValidator>();

        // WCA account (phase 1): sign in, sign up and link with the WCA.
        services.AddWcaOAuth(configuration);
        services.AddOptions<WcaOAuthOptions>()
            .Validate(
                o => !o.Simulator || !string.Equals(configuration["App:Mode"], nameof(Ams.SharedKernel.Configuration.AppMode.Production), StringComparison.OrdinalIgnoreCase),
                "Wca:OAuth:Simulator must not be enabled when App:Mode is Production.")
            .ValidateOnStart();
        services.AddSingleton<WcaCookies>();
        services.AddScoped<WcaAccountService>();
        services.AddScoped<WcaIdCheckJob>();
        services.AddScoped<Contracts.IIdentityJobs, IdentityJobsRunner>();
        services.AddSingleton<IValidator<Contracts.WcaRegisterRequest>, WcaRegisterValidator>();

        services.AddAuthentication(AuthConstants.Scheme)
            .AddCookie(AuthConstants.Scheme, options =>
            {
                options.Cookie.Name = AuthConstants.CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.Path = "/";
                options.ExpireTimeSpan = AuthConstants.SessionIdle;
                options.SlidingExpiration = true;
                options.Events.OnValidatePrincipal = SessionCookieValidator.ValidateAsync;
                // API: never redirect to a login page.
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
            });
        services.AddAuthorization();
        services.AddAdminAuth(configuration);

        services.AddAntiforgery(options =>
        {
            options.HeaderName = AuthConstants.CsrfHeaderName;
            options.Cookie.Name = AuthConstants.CsrfCookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)retry.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                context.HttpContext.Response.ContentType = "application/problem+json";
                await context.HttpContext.Response.WriteAsJsonAsync(
                    new { type = "about:blank", title = "Demasiadas peticiones. Inténtalo de nuevo en unos minutos.", status = 429, code = "rate_limited" },
                    ct);
            };

            options.AddPolicy(AuthConstants.PolicyAuthIp, http =>
                Fixed("auth-ip:" + ClientIp(http), TimeSpan.FromMinutes(1), Settings(http).AuthIpPerMinute));
            options.AddPolicy(AuthConstants.PolicyForgot, http =>
                Fixed("forgot:" + ClientIp(http), TimeSpan.FromHours(1), Settings(http).ForgotPerHour));
            options.AddPolicy(AuthConstants.PolicyAuthAccount, http =>
                Fixed("auth-account:" + (http.User.FindFirst(AuthConstants.ClaimSub)?.Value ?? ClientIp(http)), TimeSpan.FromMinutes(1), Settings(http).AuthAccountPerMinute));
        });
        return services;
    }

    private static IdentityRateLimitOptions Settings(HttpContext http) =>
        http.RequestServices.GetRequiredService<IOptions<IdentityRateLimitOptions>>().Value;

    /// <summary>Client IP as resolved by the forwarded-headers middleware (trusted proxies only).</summary>
    private static string ClientIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static RateLimitPartition<string> Fixed(string key, TimeSpan window, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
            QueueLimit = 0,
        });

    public static IApplicationBuilder UseIdentityAuth(this IApplicationBuilder app)
    {
        app.UseAdminNoStore();
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();
        app.Use(RequireCsrfForCookieAuthenticatedWrites);
        return app;
    }

    /// <summary>Unsafe methods on <c>/api</c> by a cookie-authenticated user must carry the antiforgery header token.</summary>
    private static async Task RequireCsrfForCookieAuthenticatedWrites(HttpContext http, Func<Task> next)
    {
        var method = http.Request.Method;
        var unsafeMethod = !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method));
        if (unsafeMethod
            && http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && http.User.Identity is { IsAuthenticated: true, AuthenticationType: AuthConstants.Scheme or AdminAuth.Scheme }
            && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            http.Response.ContentType = "application/problem+json";
            await http.Response.WriteAsJsonAsync(new { type = "about:blank", title = "Falta el token CSRF o no es válido.", status = 403, code = "csrf_invalid" });
            return;
        }

        await next();
    }
}
