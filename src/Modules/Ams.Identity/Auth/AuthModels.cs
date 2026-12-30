using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using FluentValidation;

namespace Ams.Identity.Auth;

internal sealed record RegisterBody(string FirstName = "", string LastName = "", string Email = "", string Password = "", string? Altcha = null);

internal sealed record LoginBody(string Email = "", string Password = "", bool RememberMe = false, string? Altcha = null, string? ReturnUrl = null);

internal sealed record ForgotPasswordBody(string Email = "");

internal sealed record ResetPasswordBody(string Token = "", string NewPassword = "");

internal sealed record TokenBody(string Token = "");

internal sealed record UpdateAccountBody(string FirstName = "", string LastName = "", string? ContactEmail = null);

internal sealed record ChangeEmailBody(string NewEmail = "", string Password = "");

internal sealed record ChangePasswordBody(string CurrentPassword = "", string NewPassword = "");

internal sealed record StatusResponse(string Status);

internal sealed record MeResponse(
    Guid Id,
    string Username,
    string FirstName,
    string LastName,
    string LoginEmail,
    bool EmailConfirmed,
    string? ContactEmail,
    DateOnly? BirthDate,
    string? WcaId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> Roles,
    bool ShowAdminPanel,
    bool TwoFactorEnabled,
    bool HasOwnAccess = true,
    ActorResponse? Actor = null,
    bool HasChildren = false,
    bool HasGuardians = false)
{
    /// <summary>
    /// <paramref name="account"/> is the managed account (the ward while acting); <paramref name="credential"/> its own sign-in
    /// (null for a child without own access); <paramref name="roles"/> and <paramref name="actor"/> belong to the signed-in person.
    /// </summary>
    /// <param name="hasWards">The account tutors someone (it then always counts as "has children").</param>
    /// <param name="hasGuardians">Someone tutors the account.</param>
    public static MeResponse From(Account account, ApplicationCredential? credential, IReadOnlyList<string> roles, ActorResponse? actor = null, bool hasWards = false, bool hasGuardians = false) => new(
        account.Id,
        account.Username,
        account.FirstName,
        account.LastName,
        credential?.UserName ?? string.Empty,
        credential?.EmailConfirmed == true,
        account.ContactEmail,
        account.BirthDate,
        account.WcaId,
        account.CreatedAt,
        roles,
        roles.Contains(Ams.SharedKernel.Security.AdminAuth.RoleBoard), // user decision D-054: only the board sees the button
        credential?.TwoFactorEnabled == true,
        credential is not null,
        actor,
        account.HasChildren || hasWards,
        hasGuardians);
}

/// <summary>Who is acting while a guardian manages a ward's account (<c>GET /api/me</c>): the signed-in person.</summary>
internal sealed record ActorResponse(Guid AccountId, string FirstName, string LastName);

internal sealed record LoginResponse(MeResponse Me, string ReturnUrl);

/// <summary>Answer of <c>GET /api/auth/session</c> (always 200): whether a member session is active and whether to show the admin button.</summary>
/// <param name="ActingName">First name of the child account the session acts on (null on the own account).</param>
/// <param name="HasWards">The header offers "Hijos y tutores": the person ticked "Tengo hijos" or tutors at least one account.</param>
internal sealed record SessionStateResponse(bool SignedIn, bool ShowAdminPanel, string? ActingName = null, bool HasWards = false)
{
    public static readonly SessionStateResponse Anonymous = new(false, false);
}

/// <summary>Answer of <c>POST /api/auth/login</c> when the account has 2FA: no session yet, only a 5-minute ticket for <c>POST /api/auth/login/2fa</c>.</summary>
internal sealed record TwoFactorRequiredResponse(string Status, string Ticket, int ExpiresInSeconds);

internal sealed record TwoFactorLoginBody(string Ticket = "", string Code = "");

internal sealed record TwoFactorPasswordBody(string Password = "");

internal sealed record TwoFactorConfirmBody(string Code = "");

internal sealed record TwoFactorDisableBody(string Password = "", string Code = "");

internal sealed record TwoFactorStatusResponse(bool Enabled, int RecoveryCodesRemaining);

internal sealed record TwoFactorSetupResponse(string Secret, string OtpAuthUri);

internal sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

internal sealed record SessionResponse(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, string? UserAgent, bool Current);

internal sealed record CsrfResponse(string HeaderName, string Token);

internal sealed class ForgotPasswordValidator : AbstractValidator<ForgotPasswordBody>
{
    public ForgotPasswordValidator() => RuleFor(x => x.Email).MaximumLength(IdentityRules.EmailMaxLength * 2);
}

internal sealed class ResetPasswordValidator : AbstractValidator<ResetPasswordBody>
{
    public ResetPasswordValidator()
    {
        RuleFor(x => x.Token).Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("token_required");
        RuleFor(x => x.NewPassword).Password();
    }
}

internal sealed class TokenValidator : AbstractValidator<TokenBody>
{
    public TokenValidator() => RuleFor(x => x.Token).Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("token_required");
}

internal sealed class UpdateAccountValidator : AbstractValidator<UpdateAccountBody>
{
    public UpdateAccountValidator()
    {
        RuleFor(x => x.FirstName).PersonName();
        RuleFor(x => x.LastName).PersonName();
        When(x => !string.IsNullOrWhiteSpace(x.ContactEmail), () => RuleFor(x => x.ContactEmail!).Email());
    }
}

internal sealed class ChangeEmailValidator : AbstractValidator<ChangeEmailBody>
{
    public ChangeEmailValidator()
    {
        RuleFor(x => x.NewEmail).Email();
        RuleFor(x => x.Password).Must(p => !string.IsNullOrEmpty(p)).WithMessage("password_required");
    }
}

internal sealed class ChangePasswordValidator : AbstractValidator<ChangePasswordBody>
{
    public ChangePasswordValidator()
    {
        RuleFor(x => x.CurrentPassword).Must(p => !string.IsNullOrEmpty(p)).WithMessage("password_required");
        RuleFor(x => x.NewPassword).Password();
    }
}

/// <summary>Runs the registered <see cref="IValidator{T}"/> on the body argument and answers 400 with error codes per field.</summary>
internal sealed class ValidationFilter<T> : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var body = context.Arguments.OfType<T>().FirstOrDefault();
        if (body is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["body_required"] });
        }

        var validator = context.HttpContext.RequestServices.GetRequiredService<IValidator<T>>();
        var result = await validator.ValidateAsync(body, context.HttpContext.RequestAborted);
        return result.IsValid ? await next(context) : TypedResults.ValidationProblem(CredentialService.ToErrors(result));
    }
}

internal sealed class TwoFactorLoginValidator : AbstractValidator<TwoFactorLoginBody>
{
    public TwoFactorLoginValidator()
    {
        RuleFor(x => x.Ticket).Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("ticket_required");
        RuleFor(x => x.Code).Must(c => !string.IsNullOrWhiteSpace(c) && c.Length <= 30).WithMessage("code_required");
    }
}

internal sealed class TwoFactorPasswordValidator : AbstractValidator<TwoFactorPasswordBody>
{
    public TwoFactorPasswordValidator() =>
        RuleFor(x => x.Password).Must(p => !string.IsNullOrEmpty(p) && p.Length <= IdentityRules.PasswordMaxLength).WithMessage("password_required");
}

internal sealed class TwoFactorConfirmValidator : AbstractValidator<TwoFactorConfirmBody>
{
    public TwoFactorConfirmValidator() =>
        RuleFor(x => x.Code).Must(c => !string.IsNullOrWhiteSpace(c) && c.Length <= 30).WithMessage("code_required");
}

internal sealed class TwoFactorDisableValidator : AbstractValidator<TwoFactorDisableBody>
{
    public TwoFactorDisableValidator()
    {
        RuleFor(x => x.Password).Must(p => !string.IsNullOrEmpty(p) && p.Length <= IdentityRules.PasswordMaxLength).WithMessage("password_required");
        RuleFor(x => x.Code).Must(c => !string.IsNullOrWhiteSpace(c) && c.Length <= 30).WithMessage("code_required");
    }
}
