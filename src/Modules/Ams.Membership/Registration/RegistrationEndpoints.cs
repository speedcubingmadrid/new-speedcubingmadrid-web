using Ams.Identity.Contracts;
using Ams.Membership.Application;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ams.Membership.Registration;

internal sealed record RegisterGuardianBody(string FullName = "", string? Nif = null, string Email = "", string? Phone = null);

internal sealed record RegisterConsentBody(string Type = "", bool Granted = false, string TextVersion = "");

internal sealed record RegisterBody(
    string FirstName = "",
    string LastName = "",
    string Email = "",
    string Password = "",
    string? BirthDate = null,
    RegisterGuardianBody? Guardian = null,
    List<RegisterConsentBody>? Consents = null,
    string? Altcha = null,
    string? Nif = null,
    bool Wca = false);

internal sealed record ConsentTextResponse(string Type, string TextVersion, string Text, bool Required);

internal sealed record RegisterStatusResponse(string Status);

/// <summary>
/// Anonymous routes under <c>/api/membership</c>: the combined registration (account + birth date + guardian + consents) and the
/// public consent texts. Orchestrates Identity (<see cref="IIdentityApi"/>) and this module without touching either's schema.
/// </summary>
internal static class RegistrationEndpoints
{
    /// <summary>Same fixed-window policy as <c>/api/auth/*</c> (defined by the Identity module; name duplicated on purpose).</summary>
    private const string AuthIpPolicy = "auth-ip";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/membership");
        group.MapPost("/register", Register)
            .RequireRateLimiting(AuthIpPolicy)
            .AddEndpointFilter(NoStoreFilter);
        group.MapGet("/consent-texts", GetConsentTexts);
        return endpoints;
    }

    private static ValueTask<object?> NoStoreFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return next(context);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.Ok<IEnumerable<ConsentTextResponse>> GetConsentTexts(HttpContext http)
    {
        http.Response.Headers.CacheControl = "public, max-age=300";
        return TypedResults.Ok(ConsentTypes.All.Select(t =>
            new ConsentTextResponse(t, ConsentTypes.CurrentVersion, ConsentTexts.Current(t), ConsentTypes.IsRequired(t))));
    }

    private static async Task<IResult> Register(
        RegisterBody? body,
        IAltchaService altcha,
        IIdentityApi identity,
        RegistrationOrchestrator orchestrator,
        CancellationToken ct)
    {
        if (body?.Wca == true)
        {
            return await RegisterWithWcaAsync(body, identity, orchestrator, ct);
        }

        if (!altcha.Verify(body?.Altcha))
        {
            return TypedResults.Problem(
                title: "La comprobación anti-spam no es válida o ha caducado.",
                statusCode: 400,
                extensions: new Dictionary<string, object?> { ["code"] = "altcha_invalid" });
        }

        var account = new RegisterAccountRequest(body!.FirstName, body.LastName, body.Email, body.Password);
        var errors = new Dictionary<string, string[]>();
        foreach (var (field, codes) in await identity.ValidateRegistrationAsync(account, ct))
        {
            errors[field] = codes;
        }

        var guardian = body.Guardian is null ? null : new GuardianData(body.Guardian.FullName, body.Guardian.Nif, body.Guardian.Email, body.Guardian.Phone);
        var consents = body.Consents?.Select(c => new ConsentAnswer(c.Type, c.Granted, c.TextVersion)).ToArray();
        var plan = orchestrator.Plan(body.BirthDate, body.Nif, guardian, consents, errors);
        if (errors.Count > 0 || plan is null)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await orchestrator.RegisterAsync(account, plan, ct);

        // Created, EmailAlreadyRegistered and a failure saving the membership data all answer identically (Q-001).
        return Pending();
    }

    /// <summary>
    /// <c>wca: true</c>: sign-up after "Entrar con la WCA" found no account. No password and no ALTCHA (the WCA sign-in is the
    /// proof, and the pending sign-up cookie is single use); the rest of the data is the same as a normal registration.
    /// </summary>
    private static async Task<IResult> RegisterWithWcaAsync(RegisterBody body, IIdentityApi identity, RegistrationOrchestrator orchestrator, CancellationToken ct)
    {
        var account = new WcaRegisterRequest(body.FirstName, body.LastName, body.Email);
        var errors = new Dictionary<string, string[]>();
        foreach (var (field, codes) in await identity.ValidateWcaRegistrationAsync(account, ct))
        {
            errors[field] = codes;
        }

        var guardian = body.Guardian is null ? null : new GuardianData(body.Guardian.FullName, body.Guardian.Nif, body.Guardian.Email, body.Guardian.Phone);
        var consents = body.Consents?.Select(c => new ConsentAnswer(c.Type, c.Granted, c.TextVersion)).ToArray();
        var plan = orchestrator.Plan(body.BirthDate, body.Nif, guardian, consents, errors);
        if (errors.Count > 0 || plan is null)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await orchestrator.RegisterWithWcaAsync(account, plan, ct);
        return result.Outcome switch
        {
            RegisterOutcome.WcaSignupExpired => Problem(400, "wca_signup_expired", "Han pasado más de 30 minutos. Vuelve a entrar con la WCA."),
            RegisterOutcome.WcaConflict when result.ErrorCode == "wca_id_has_account" =>
                Problem(409, "wca_id_has_account", "Ya tienes una cuenta en esta web con ese WCA ID. Entra con tu correo y contraseña y vincula la WCA desde Mi cuenta → Acceso."),
            RegisterOutcome.WcaConflict when result.ErrorCode == "wca_already_linked" =>
                Problem(409, "wca_already_linked", "Esta cuenta de la WCA ya tiene cuenta en la web: entra con la WCA."),
            RegisterOutcome.WcaConflict =>
                Problem(409, result.ErrorCode ?? "wca_id_taken", "Tu WCA ID ya está en otra cuenta de la web. Hemos avisado a la junta para resolverlo."),
            RegisterOutcome.Invalid => TypedResults.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value)),
            _ => Pending(),
        };
    }

    private static Microsoft.AspNetCore.Http.HttpResults.JsonHttpResult<RegisterStatusResponse> Pending() =>
        TypedResults.Json(new RegisterStatusResponse("pending_confirmation"), statusCode: StatusCodes.Status202Accepted);

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Problem(int status, string code, string title) =>
        TypedResults.Problem(title: title, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}
