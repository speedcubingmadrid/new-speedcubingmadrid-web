using System.Threading.RateLimiting;
using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Registration;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Join;

/// <summary>Section <c>Membership:Join</c> (env <c>Membership__Join__RateLimitPerHour</c>).</summary>
internal sealed class JoinOptions
{
    public const string SectionName = "Membership:Join";

    /// <summary>Join attempts per client IP (anonymous) or per account (signed in) per hour.</summary>
    public int RateLimitPerHour { get; set; } = 5;
}

/// <summary>
/// Body of <c>POST /api/membership/join</c>. Anonymous callers send everything; signed-in callers only
/// <c>birthDate</c>, <c>guardian</c> and <c>consents</c> (the other fields are ignored).
/// </summary>
internal sealed record JoinBody(
    string FirstName = "",
    string LastName = "",
    string Email = "",
    string Password = "",
    string? BirthDate = null,
    RegisterGuardianBody? Guardian = null,
    List<RegisterConsentBody>? Consents = null,
    string? Altcha = null,
    string? Nif = null)
{
    public GuardianData? GuardianData() =>
        Guardian is null ? null : new GuardianData(Guardian.FullName, Guardian.Nif, Guardian.Email, Guardian.Phone);

    public ConsentAnswer[]? ConsentAnswers() => Consents?.Select(c => new ConsentAnswer(c.Type, c.Granted, c.TextVersion)).ToArray();
}

internal sealed record CheckoutResponse(string CheckoutUrl, string SessionId);

/// <summary><c>POST /api/membership/join</c> and <c>POST /api/membership/checkout</c> (M3.4).</summary>
internal static class JoinEndpoints
{
    public const string RateLimitPolicy = "membership-join";

    public static IServiceCollection AddMembershipJoin(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<JoinOptions>(configuration.GetSection(JoinOptions.SectionName));
        services.AddRateLimiter(options => options.AddPolicy(RateLimitPolicy, http =>
        {
            var account = http.RequestServices.GetRequiredService<ICurrentUser>().AccountId;
            return RateLimitPartition.GetFixedWindowLimiter(
                "membership-join:" + (account?.ToString() ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, http.RequestServices.GetRequiredService<IOptions<JoinOptions>>().Value.RateLimitPerHour),
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0,
                });
        }));
        services.AddScoped<Status.MembershipStateReader>();
        services.AddScoped<CheckoutService>();
        services.AddScoped<JoinService>();
        return services;
    }

    public static IEndpointRouteBuilder MapJoin(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/membership");
        group.MapPost("/join", Join).RequireRateLimiting(RateLimitPolicy).AddEndpointFilter(NoStoreFilter);
        group.MapPost("/checkout", Checkout).RequireAuthorization().AddEndpointFilter(NoStoreFilter);
        return endpoints;
    }

    internal static ValueTask<object?> NoStoreFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "private, no-store";
        return next(context);
    }

    internal static IResult Problem(int status, string code, string title) =>
        TypedResults.Problem(title: title, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    internal static IResult AlreadyMember() => Problem(409, "already_member", "Ya eres socio o socia.");

    internal static IResult ProfileIncomplete() =>
        Problem(409, "profile_incomplete", "Faltan datos de tu perfil para poder pagar la cuota.");

    internal static IResult ProviderUnavailable() =>
        Problem(502, "payment_provider_unavailable", "El proveedor de pagos no está disponible. Inténtalo de nuevo en unos minutos.");

    private static async Task<IResult> Join(
        JoinBody? body,
        ICurrentUser user,
        IAltchaService altcha,
        JoinService join,
        CancellationToken ct)
    {
        body ??= new JoinBody();
        JoinResult result;
        if (user.AccountId is { } real)
        {
            result = await join.JoinSignedInAsync(user.ActingAsId ?? real, body, ct, real);
        }
        else
        {
            if (!altcha.Verify(body.Altcha))
            {
                return Problem(400, "altcha_invalid", "La comprobación anti-spam no es válida o ha caducado.");
            }

            result = await join.JoinAnonymousAsync(new RegisterAccountRequest(body.FirstName, body.LastName, body.Email, body.Password), body, ct);
        }

        return Map(result.Outcome, result.Checkout, result.Errors);
    }

    private static async Task<IResult> Checkout(ICurrentUser user, CheckoutService checkout, CancellationToken ct)
    {
        if (user.AccountId is not { } real)
        {
            return TypedResults.Unauthorized();
        }

        var result = await checkout.StartAsync(user.ActingAsId ?? real, ct);
        return Map(
            result.Outcome switch
            {
                CheckoutOutcome.Ok => JoinOutcome.Ok,
                CheckoutOutcome.AlreadyMember => JoinOutcome.AlreadyMember,
                CheckoutOutcome.ProfileIncomplete => JoinOutcome.ProfileIncomplete,
                _ => JoinOutcome.ProviderUnavailable,
            },
            result,
            null);
    }

    private static IResult Map(JoinOutcome outcome, CheckoutResult? checkout, IReadOnlyDictionary<string, string[]>? errors) => outcome switch
    {
        JoinOutcome.Ok => TypedResults.Ok(new CheckoutResponse(checkout!.CheckoutUrl!, checkout.SessionId!)),
        JoinOutcome.Invalid => TypedResults.ValidationProblem(errors!.ToDictionary(e => e.Key, e => e.Value)),
        JoinOutcome.AccountExists => Problem(409, "account_exists", "Ya tienes cuenta: inicia sesión para hacerte socio."),
        JoinOutcome.AlreadyMember => AlreadyMember(),
        JoinOutcome.ProfileIncomplete => ProfileIncomplete(),
        _ => ProviderUnavailable(),
    };
}
