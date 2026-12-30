using Ams.Identity.Auth;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Guardians;

internal sealed record CreateWardBody(string FirstName = "", string LastName = "", DateOnly? BirthDate = null);

internal sealed record EmailBody(string Email = "");

internal sealed record ActingAsBody(Guid? AccountId = null);

internal sealed record HasChildrenBody(bool HasChildren = false);

internal sealed record OwnAccessBody(string Token = "", string Password = "");

internal sealed record CreatedWardResponse(Guid AccountId);

internal sealed record InvitationInfoResponse(string WardName);

internal sealed record OwnAccessInfoResponse(string Email);

internal sealed class CreateWardValidator : AbstractValidator<CreateWardBody>
{
    public CreateWardValidator(TimeProvider time)
    {
        RuleFor(x => x.FirstName).PersonName();
        RuleFor(x => x.LastName).PersonName();
        RuleFor(x => x.BirthDate).NotNull().WithMessage("birth_date_required");
        When(x => x.BirthDate is not null, () => RuleFor(x => x.BirthDate!.Value).BirthDate(time).OverridePropertyName("birthDate"));
    }
}

internal sealed class EmailBodyValidator : AbstractValidator<EmailBody>
{
    public EmailBodyValidator() => RuleFor(x => x.Email).Email();
}

internal sealed class OwnAccessValidator : AbstractValidator<OwnAccessBody>
{
    public OwnAccessValidator()
    {
        RuleFor(x => x.Token).Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("token_required");
        RuleFor(x => x.Password).Password();
    }
}

/// <summary>
/// Guardianship routes (phase 1b, <c>p1-guardians.md</c>). The <c>/api/me/wards</c> and acting-as routes always work on the
/// signed-in person's own account (<c>sub</c>), also while acting on a child.
/// </summary>
internal static class GuardianEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/api/me").RequireAuthorization().AddEndpointFilter(NoStore);
        me.MapGet("/wards", ListWards).Produces<WardsResponse>();
        me.MapPost("/wards", CreateWard).AddEndpointFilter<ValidationFilter<CreateWardBody>>()
            .Produces<CreatedWardResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        me.MapGet("/wards/{id:guid}/guardians", ListGuardians).Produces<GuardiansResponse>().ProducesProblem(StatusCodes.Status403Forbidden);
        me.MapPost("/wards/{id:guid}/guardians", InviteGuardian).AddEndpointFilter<ValidationFilter<EmailBody>>()
            .RequireRateLimiting(AuthConstants.PolicyAuthAccount)
            .Produces(StatusCodes.Status204NoContent).ProducesValidationProblem().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        me.MapDelete("/wards/{id:guid}/guardians/{guardianId:guid}", RemoveGuardian)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        me.MapDelete("/wards/{id:guid}/invitations/{invitationId:guid}", CancelInvitation)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        me.MapPost("/wards/{id:guid}/access", InviteOwnAccess).AddEndpointFilter<ValidationFilter<EmailBody>>()
            .RequireRateLimiting(AuthConstants.PolicyAuthAccount)
            .Produces(StatusCodes.Status204NoContent).ProducesValidationProblem().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        me.MapPut("/has-children", SetHasChildren).RequireOwnAccount()
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status409Conflict);
        me.MapPost("/guardians/end", EndAsAdult).RequireOwnAccount()
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        me.MapPost("/acting-as", SetActingAs).Produces<MeResponse>().ProducesProblem(StatusCodes.Status403Forbidden);
        me.MapPost("/guardian-invitations/accept", AcceptInvitation).AddEndpointFilter<ValidationFilter<TokenBody>>()
            .RequireRateLimiting(AuthConstants.PolicyAuthAccount)
            .Produces<CreatedWardResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);

        // Anonymous pages opened from the e-mails: they only show the name / address and then post.
        var auth = endpoints.MapGroup("/api/auth").RequireRateLimiting(AuthConstants.PolicyAuthIp).AddEndpointFilter(NoStore);
        auth.MapGet("/guardian-invitations", InvitationInfo).AllowAnonymous().Produces<InvitationInfoResponse>().ProducesProblem(StatusCodes.Status400BadRequest);
        auth.MapGet("/ward-access", OwnAccessInfo).AllowAnonymous().Produces<OwnAccessInfoResponse>().ProducesProblem(StatusCodes.Status400BadRequest);
        auth.MapPost("/ward-access", CreateOwnAccess).AllowAnonymous().AddEndpointFilter<ValidationFilter<OwnAccessBody>>()
            .Produces<MeResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);
        return endpoints;
    }

    private static ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return next(context);
    }

    private static IResult Fail(GuardianResult result) => result.Error switch
    {
        GuardianErrors.NotGuardian => AuthEndpoints.Problem(403, result.Error, "No eres tutor de esta cuenta."),
        GuardianErrors.NotFound => AuthEndpoints.Problem(404, result.Error, "No existe."),
        GuardianErrors.InvalidToken => AuthEndpoints.Problem(400, result.Error, "El enlace no es válido o ha caducado."),
        GuardianErrors.WardAdult => AuthEndpoints.Problem(400, result.Error, "Solo se pueden añadir cuentas de menores de 18 años."),
        GuardianErrors.GuardianMinor => AuthEndpoints.Problem(409, result.Error, "Un menor de edad no puede ser tutor."),
        GuardianErrors.TooManyWards => AuthEndpoints.Problem(409, result.Error, "Has llegado al máximo de cuentas tuteladas. Escríbenos si necesitas más."),
        GuardianErrors.InvitationOpen => AuthEndpoints.Problem(409, result.Error, "Ya hay una invitación pendiente para ese correo."),
        GuardianErrors.Cycle => AuthEndpoints.Problem(409, result.Error, "Esa cuenta no puede ser tutora de esta."),
        GuardianErrors.AlreadyGuardian => AuthEndpoints.Problem(409, result.Error, "Ya eres tutor de esta cuenta."),
        GuardianErrors.LastGuardian => AuthEndpoints.Problem(409, result.Error, "Es el único tutor de una cuenta sin acceso propio: no se puede quitar."),
        GuardianErrors.HasOwnAccess => AuthEndpoints.Problem(409, result.Error, "Esta cuenta ya tiene acceso propio."),
        GuardianErrors.EmailTaken => AuthEndpoints.Problem(409, result.Error, "Ese correo ya se usa para entrar en otra cuenta."),
        GuardianErrors.NotAdult => AuthEndpoints.Problem(409, result.Error, "Solo puedes terminar las tutelas cuando cumplas 18 años."),
        GuardianErrors.HasWards => AuthEndpoints.Problem(409, result.Error, "Tienes hijos a tu cargo en la web: no puedes desmarcarlo."),
        _ => AuthEndpoints.Problem(400, result.Error ?? "error", "No se ha podido completar."),
    };

    /// <summary><c>PUT /api/me/has-children {hasChildren}</c>: "Tengo hijos" in Mi cuenta > Datos.</summary>
    private static async Task<IResult> SetHasChildren(HasChildrenBody body, HttpContext http, GuardianshipService guardians, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller) ? NoContentOr(await guardians.SetHasChildrenAsync(caller.AccountId, body.HasChildren, ct)) : TypedResults.Unauthorized();

    /// <summary><c>POST /api/me/guardians/end</c>: an adult ends every guardianship over its own account (spec "Al cumplir 18 años").</summary>
    private static async Task<IResult> EndAsAdult(HttpContext http, GuardianshipService guardians, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller) ? NoContentOr(await guardians.EndAsAdultAsync(caller.AccountId, ct)) : TypedResults.Unauthorized();

    private static async Task<IResult> ListWards(HttpContext http, GuardianshipService guardians, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller) ? TypedResults.Ok(await guardians.ListAsync(caller.AccountId, ct)) : TypedResults.Unauthorized();

    private static async Task<IResult> CreateWard(CreateWardBody body, HttpContext http, GuardianshipService guardians, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var result = await guardians.CreateWardAsync(caller.AccountId, body.FirstName, body.LastName, body.BirthDate!.Value, ct);
        return result.Succeeded ? TypedResults.Created((string?)null, new CreatedWardResponse(result.Id!.Value)) : Fail(result);
    }

    private static async Task<IResult> ListGuardians(Guid id, HttpContext http, GuardianshipService guardians, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        return await guardians.GuardiansOfAsync(caller.AccountId, id, ct) is { } list
            ? TypedResults.Ok(list)
            : Fail(GuardianResult.Fail(GuardianErrors.NotGuardian));
    }

    private static async Task<IResult> InviteGuardian(Guid id, EmailBody body, HttpContext http, GuardianshipService guardians, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller)
            ? NoContentOr(await guardians.InviteAsync(caller.AccountId, id, body.Email, ct))
            : TypedResults.Unauthorized();

    private static async Task<IResult> RemoveGuardian(Guid id, Guid guardianId, HttpContext http, GuardianshipService guardians, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller)
            ? NoContentOr(await guardians.RemoveAsync(caller.AccountId, id, guardianId, ct))
            : TypedResults.Unauthorized();

    private static async Task<IResult> CancelInvitation(Guid id, Guid invitationId, HttpContext http, GuardianshipService guardians, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller)
            ? NoContentOr(await guardians.CancelInvitationAsync(caller.AccountId, id, invitationId, ct))
            : TypedResults.Unauthorized();

    private static async Task<IResult> InviteOwnAccess(Guid id, EmailBody body, HttpContext http, GuardianshipService guardians, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller)
            ? NoContentOr(await guardians.InviteOwnAccessAsync(caller.AccountId, id, body.Email, ct))
            : TypedResults.Unauthorized();

    private static IResult NoContentOr(GuardianResult result) => result.Succeeded ? TypedResults.NoContent() : Fail(result);

    /// <summary>Switches the session to a ward's account (or back with null) and remembers it for the next sign-in.</summary>
    private static async Task<IResult> SetActingAs(
        ActingAsBody body,
        HttpContext http,
        GuardianshipService guardians,
        ISessionService sessions,
        IdentityDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var target = body.AccountId == caller.AccountId ? null : body.AccountId;
        if (target is { } ward && !await guardians.IsActiveGuardianAsync(caller.AccountId, ward, ct))
        {
            return Fail(GuardianResult.Fail(GuardianErrors.NotGuardian));
        }

        await sessions.SetActingAsync(caller.SessionId, target, ct);
        await db.Accounts.Where(a => a.Id == caller.AccountId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.LastActingAccountId, target), ct);
        if (target is not null)
        {
            await audit.RecordAsync(GuardianAuditActions.ActingSwitched, "account", target.Value.ToString(), new { guardian = caller.AccountId }, ct);
        }

        var subject = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == (target ?? caller.AccountId), ct);
        return TypedResults.Ok(await AuthEndpoints.MeAsync(db, caller with { ActingAs = target }, subject, ct));
    }

    private static async Task<IResult> AcceptInvitation(TokenBody body, HttpContext http, GuardianshipService guardians, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var result = await guardians.AcceptAsync(caller.AccountId, body.Token, ct);
        return result.Succeeded ? TypedResults.Ok(new CreatedWardResponse(result.Id!.Value)) : Fail(result);
    }

    private static async Task<IResult> InvitationInfo(string? token, GuardianshipService guardians, CancellationToken ct) =>
        await guardians.InvitationWardNameAsync(token, ct) is { } name
            ? TypedResults.Ok(new InvitationInfoResponse(name))
            : Fail(GuardianResult.Fail(GuardianErrors.InvalidToken));

    private static async Task<IResult> OwnAccessInfo(string? token, EmailTokenService tokens, CancellationToken ct) =>
        await tokens.PeekAsync(token, EmailTokenPurpose.WardAccess, ct) is { NewEmail: { } email }
            ? TypedResults.Ok(new OwnAccessInfoResponse(email))
            : Fail(GuardianResult.Fail(GuardianErrors.InvalidToken));

    /// <summary>The child chooses its password from the own-access link and is signed in (no 2FA yet: it has just been created).</summary>
    private static async Task<IResult> CreateOwnAccess(
        OwnAccessBody body,
        GuardianshipService guardians,
        CredentialService credentials,
        SignInService signIn,
        IdentityDbContext db,
        CancellationToken ct)
    {
        var passwordErrors = await credentials.ValidatePasswordAsync(body.Password);
        if (passwordErrors.Length > 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["password"] = passwordErrors });
        }

        var (credential, error) = await guardians.CreateOwnAccessAsync(body.Token, body.Password, ct);
        if (credential is null)
        {
            return Fail(GuardianResult.Fail(error!));
        }

        var sessionId = await signIn.SignInAsync(credential, rememberMe: false, ct);
        var account = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == credential.AccountId, ct);
        return TypedResults.Ok(await AuthEndpoints.MeAsync(db, new Caller(credential.AccountId, credential.Id, sessionId), account, ct));
    }
}
