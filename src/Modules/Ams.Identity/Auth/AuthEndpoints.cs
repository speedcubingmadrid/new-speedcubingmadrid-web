using Ams.Identity.Admin;
using Ams.Identity.Contracts;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Auth;

/// <summary>Routes <c>/api/auth</c>, <c>/api/me</c> and <c>/api/altcha</c> (M2.4-M2.6). Error bodies are ProblemDetails with a stable <c>code</c>.</summary>
internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/altcha/challenge", (IAltchaService altcha, HttpContext http) =>
        {
            NoStore(http);
            return TypedResults.Ok(altcha.CreateChallenge());
        }).RequireRateLimiting(AuthConstants.PolicyAuthIp);

        var auth = endpoints.MapGroup("/api/auth")
            .RequireRateLimiting(AuthConstants.PolicyAuthIp)
            .AddEndpointFilter(NoStoreFilter);
        auth.MapGet("/csrf", GetCsrf);
        // Header of every public page: always 200, so anonymous visitors do not log a 401 in the browser console
        // (Lighthouse best practices, 2026-12-10). Only what the menu needs; the full profile stays behind /api/me.
        auth.MapGet("/session", GetSession).AddEndpointFilter(NoStoreFilter);
        auth.MapPost("/register", Register);
        auth.MapPost("/login", Login);
        auth.MapPost("/login/2fa", LoginTwoFactor).AddEndpointFilter<ValidationFilter<TwoFactorLoginBody>>();
        auth.MapPost("/logout", Logout);
        // "Close all sessions" link of the alert e-mails. The web page behind the link only shows a button (GET changes nothing); this POST does the work.
        auth.MapPost("/close-sessions", CloseSessions).AddEndpointFilter<ValidationFilter<TokenBody>>();
        auth.MapPost("/confirm-email", ConfirmEmail).AddEndpointFilter<ValidationFilter<TokenBody>>();

        // Deactivation for inactivity: the e-mail link reactivates; from the login page a new link is asked with the password.
        auth.MapPost("/reactivate", Reactivate).AddEndpointFilter<ValidationFilter<TokenBody>>();
        auth.MapPost("/reactivation/resend", ResendReactivation).RequireRateLimiting(AuthConstants.PolicyForgot);
        auth.MapPost("/forgot-password", ForgotPassword).AddEndpointFilter<ValidationFilter<ForgotPasswordBody>>()
            .RequireRateLimiting(AuthConstants.PolicyForgot);
        auth.MapPost("/reset-password", ResetPassword).AddEndpointFilter<ValidationFilter<ResetPasswordBody>>();

        var me = endpoints.MapGroup("/api/me")
            .RequireAuthorization()
            .AddEndpointFilter(NoStoreFilter);
        me.MapGet("", GetMe);
        me.MapPut("/account", UpdateAccount).AddEndpointFilter<ValidationFilter<UpdateAccountBody>>();
        // "No me ha llegado el correo de confirmación": a new link to the login e-mail, at most one every few minutes.
        me.MapPost("/resend-confirmation", ResendConfirmation).RequireRateLimiting(AuthConstants.PolicyAuthAccount).RequireOwnAccount();
        me.MapPut("/email", ChangeEmail).AddEndpointFilter<ValidationFilter<ChangeEmailBody>>()
            .RequireRateLimiting(AuthConstants.PolicyAuthAccount).RequireOwnAccount();
        me.MapPut("/password", ChangePassword).AddEndpointFilter<ValidationFilter<ChangePasswordBody>>()
            .RequireRateLimiting(AuthConstants.PolicyAuthAccount).RequireOwnAccount();
        var twoFactor = me.MapGroup("/2fa").RequireRateLimiting(AuthConstants.PolicyAuthAccount).RequireOwnAccount();
        twoFactor.MapGet("", TwoFactorStatus);
        twoFactor.MapPost("/setup", TwoFactorSetupAsync).AddEndpointFilter<ValidationFilter<TwoFactorPasswordBody>>();
        twoFactor.MapPost("/confirm", TwoFactorConfirm).AddEndpointFilter<ValidationFilter<TwoFactorConfirmBody>>();
        twoFactor.MapPost("/disable", TwoFactorDisable).AddEndpointFilter<ValidationFilter<TwoFactorDisableBody>>();
        twoFactor.MapPost("/recovery-codes", TwoFactorNewRecoveryCodes).AddEndpointFilter<ValidationFilter<TwoFactorDisableBody>>();
        me.MapGet("/sessions", ListSessions).RequireOwnAccount();
        me.MapDelete("/sessions", RevokeOtherSessions).RequireOwnAccount();
        me.MapDelete("/sessions/{id:guid}", RevokeSession).RequireOwnAccount();
        WcaEndpoints.Map(endpoints);
        WcaWardEndpoints.Map(endpoints);
        Guardians.GuardianEndpoints.Map(endpoints);
        WcaSimulatorEndpoints.Map(endpoints);
        return endpoints;
    }

    private static ValueTask<object?> NoStoreFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        NoStore(context.HttpContext);
        return next(context);
    }

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

    internal static IResult Problem(int status, string code, string title) =>
        TypedResults.Problem(title: title, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    private static async Task<Microsoft.AspNetCore.Http.HttpResults.Ok<CsrfResponse>> GetCsrf(IAntiforgery antiforgery, HttpContext http, string? scope)
    {
        // Antiforgery tokens are bound to the signed-in principal. The admin panel (admin cookie) asks with ?scope=admin;
        // without a member session the admin cookie is used automatically. `/api/admin/csrf` does the same.
        if (scope == "admin" || http.User.Identity?.IsAuthenticated != true)
        {
            var admin = await http.AuthenticateAsync(Ams.SharedKernel.Security.AdminAuth.Scheme);
            if (admin.Succeeded)
            {
                return TypedResults.Ok(Admin.AdminEndpoints.IssueCsrf(http, antiforgery, admin.Principal));
            }
        }

        var tokens = antiforgery.GetAndStoreTokens(http);
        return TypedResults.Ok(new CsrfResponse(AuthConstants.CsrfHeaderName, tokens.RequestToken ?? string.Empty));
    }

    // ---- anonymous flows -------------------------------------------------------------------------------------------

    private static async Task<IResult> Register(RegisterBody body, IAltchaService altcha, IIdentityApi api, CancellationToken ct)
    {
        if (!altcha.Verify(body?.Altcha))
        {
            return Problem(400, "altcha_invalid", "La comprobación anti-spam no es válida o ha caducado.");
        }

        var result = await api.RegisterAsync(new RegisterAccountRequest(body!.FirstName, body.LastName, body.Email, body.Password), signIn: false, ct);
        return result.Outcome == RegisterOutcome.Invalid
            ? TypedResults.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value))
            : TypedResults.Json(new StatusResponse("pending_confirmation"), statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> Login(
        LoginBody body,
        HttpContext http,
        CredentialService credentials,
        LoginFailureTracker failures,
        IAltchaService altcha,
        SignInService signIn,
        LoginTicketService tickets,
        IdentityDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var email = IdentityRules.NormalizeEmail(body?.Email);
        if (body is null || email.Length == 0 || string.IsNullOrEmpty(body.Password))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["credentials_required"] });
        }

        var key = LoginFailureTracker.Key(http.Connection.RemoteIpAddress?.ToString(), email);
        if (failures.RequiresAltcha(key) && !altcha.Verify(body.Altcha))
        {
            return Problem(401, "altcha_required", "Completa la comprobación anti-spam para continuar.");
        }

        var credential = email.Length <= IdentityRules.EmailMaxLength && body.Password.Length <= IdentityRules.PasswordMaxLength
            ? await credentials.FindByEmailAsync(email)
            : null;
        var success = false;
        var newlyLocked = false;
        if (credential is null)
        {
            credentials.BurnPasswordCheck(body.Password);
        }
        else
        {
            var passwordOk = await credentials.CheckPasswordAsync(credential, body.Password);
            var lockedOut = await credentials.IsLockedOutAsync(credential);
            if (passwordOk && !lockedOut)
            {
                success = true;
            }
            else if (!passwordOk && !lockedOut)
            {
                await credentials.RegisterFailureAsync(credential);
                newlyLocked = await credentials.IsLockedOutAsync(credential);
            }
        }

        if (!success)
        {
            // Audit for the board alerts: one row per failed attempt, written for unknown e-mails too (without entity id, no e-mail/IP
            // in data) so the response time and the visible behaviour stay the same (Q-001).
            await audit.RecordAsync(SecurityAuditActions.LoginFailed, "account", credential?.AccountId.ToString(), null, ct);
            if (newlyLocked)
            {
                await audit.RecordAsync(SecurityAuditActions.LockedOut, "account", credential!.AccountId.ToString(), null, ct);
            }

            // Identical for unknown e-mail, wrong password and locked account (Q-001).
            var count = failures.RecordFailure(key);
            return TypedResults.Problem(
                title: "Correo o contraseña incorrectos.",
                statusCode: 401,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "invalid_credentials",
                    ["altchaRequired"] = count >= LoginFailureTracker.AltchaThreshold,
                });
        }

        failures.Reset(key);
        if (await IsDeactivatedAsync(db, credential!.AccountId, ct))
        {
            // Only after the right password, so it reveals nothing about other people's accounts.
            return AccountInactive();
        }

        if (credential.TwoFactorEnabled)
        {
            // Second step. The failed-access counter is deliberately NOT cleared here: otherwise someone who knows the password
            // could guess codes forever (each correct password would reset the lockout). The code step clears it.
            return TypedResults.Ok(new TwoFactorRequiredResponse(
                "2fa_required",
                tickets.Create(credential, body.RememberMe, ReturnUrl.Sanitize(body.ReturnUrl)),
                (int)LoginTicketService.Lifetime.TotalSeconds));
        }

        await credentials.ResetFailuresAsync(credential);
        return await CompleteLoginAsync(credential, body.RememberMe, ReturnUrl.Sanitize(body.ReturnUrl), signIn, db, ct);
    }

    private static async Task<IResult> CompleteLoginAsync(
        ApplicationCredential credential,
        bool rememberMe,
        string returnUrl,
        SignInService signIn,
        IdentityDbContext db,
        CancellationToken ct)
    {
        await signIn.SignInAsync(credential, rememberMe, ct);
        var account = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == credential.AccountId, ct);
        return TypedResults.Ok(new LoginResponse(MeResponse.From(account, credential, await AccountRoleStore.RolesAsync(db, account.Id, ct)), returnUrl));
    }

    /// <summary>Second login step: the pending ticket plus a TOTP or recovery code. Every failure looks the same and counts towards the lockout.</summary>
    private static async Task<IResult> LoginTwoFactor(
        TwoFactorLoginBody body,
        HttpContext http,
        LoginTicketService tickets,
        TwoFactorService twoFactor,
        CredentialService credentials,
        SignInService signIn,
        IdentityDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var ticket = tickets.Read(body.Ticket);
        var credential = ticket is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.Id == ticket.CredentialId, ct);
        if (ticket is null || credential is null || credential.SecurityStamp != ticket.Stamp || !credential.TwoFactorEnabled)
        {
            return Problem(401, "invalid_ticket", "La verificación ha caducado. Vuelve a introducir tu correo y contraseña.");
        }

        var wasLocked = await credentials.IsLockedOutAsync(credential);
        if (wasLocked || !await twoFactor.VerifyAsync(credential, body.Code, ct))
        {
            await audit.RecordAsync(SecurityAuditActions.LoginFailed, "account", credential.AccountId.ToString(), null, ct);
            if (!wasLocked && await credentials.IsLockedOutAsync(credential))
            {
                await audit.RecordAsync(SecurityAuditActions.LockedOut, "account", credential.AccountId.ToString(), null, ct);
            }

            return Problem(401, "invalid_two_factor_code", "El código no es correcto.");
        }

        return await CompleteLoginAsync(credential, ticket.RememberMe, ticket.ReturnUrl, signIn, db, ct);
    }

    private static async Task<IResult> Logout(HttpContext http, ISessionService sessions, CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated == true && Caller.TryGet(http.User, out var caller))
        {
            await sessions.RevokeAsync(caller.AccountId, caller.SessionId, ct);
        }

        await http.SignOutAsync(AuthConstants.Scheme);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// "It was not me": single-use 24 h token from an alert e-mail. Revokes every session of the account and rotates the security
    /// stamp (all cookies stop validating). Works without being signed in; the token is the proof.
    /// </summary>
    private static async Task<IResult> CloseSessions(
        TokenBody body,
        EmailTokenService tokens,
        CredentialService credentials,
        IdentityDbContext db,
        ISessionService sessions,
        CancellationToken ct)
    {
        var token = await tokens.ConsumeAsync(body.Token, EmailTokenPurpose.CloseSessions, ct);
        var credential = token is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.AccountId == token.AccountId, ct);
        if (credential is null)
        {
            return InvalidToken();
        }

        await sessions.RevokeAllExceptAsync(credential.AccountId, null, ct);
        await credentials.RotateSecurityStampAsync(credential);
        return TypedResults.Ok(new StatusResponse("sessions_closed"));
    }

    private static async Task<IResult> ConfirmEmail(
        TokenBody body,
        EmailTokenService tokens,
        CredentialService credentials,
        IdentityDbContext db,
        ISessionService sessions,
        IdentityMailer mailer,
        AuthLinks links,
        CancellationToken ct)
    {
        var token = await tokens.ConsumeAsync(body.Token, EmailTokenPurpose.ConfirmEmail, ct);
        if (token is not null)
        {
            var credential = await db.Credentials.FirstOrDefaultAsync(c => c.AccountId == token.AccountId, ct);
            if (credential is null)
            {
                return InvalidToken();
            }

            credential.EmailConfirmed = true;
            await credentials.UpdateAsync(credential);
            return TypedResults.Ok(new StatusResponse("email_confirmed"));
        }

        token = await tokens.ConsumeAsync(body.Token, EmailTokenPurpose.ChangeEmail, ct);
        var changing = token is null || token.NewEmail is null
            ? null
            : await db.Credentials.FirstOrDefaultAsync(c => c.AccountId == token.AccountId, ct);
        if (token is null || changing is null)
        {
            return InvalidToken();
        }

        var oldEmail = changing.UserName!;
        if (await credentials.FindByEmailAsync(token.NewEmail!) is not null)
        {
            return InvalidToken();
        }

        changing.EmailConfirmed = true;
        var changed = await credentials.SetEmailAsync(changing, token.NewEmail!);
        if (!changed.Succeeded)
        {
            return InvalidToken();
        }

        await sessions.RevokeAllExceptAsync(changing.AccountId, null, ct);
        var name = await db.Accounts.Where(a => a.Id == changing.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
        var closeToken = await tokens.IssueCloseSessionsAsync(changing.AccountId, ct);
        mailer.Enqueue(IdentityEmails.EmailChanged(oldEmail, name, links.Reset, links.CloseSessions(closeToken), changing.AccountId));
        return TypedResults.Ok(new StatusResponse("email_changed"));
    }

    private static IResult AccountInactive() =>
        Problem(403, "account_inactive", "Tu cuenta está desactivada por inactividad. Revisa tu correo: te enviamos un enlace para reactivarla.");

    /// <summary>Accounts linked to the WCA have no password; e-mail and password changes are not offered to them (phase 1).</summary>
    private static IResult WcaAccountProblem() =>
        Problem(409, "wca_account", "Tu cuenta entra con la WCA: no tiene contraseña en esta web.");

    private static Task<bool> IsWcaAccountAsync(IdentityDbContext db, Guid accountId, CancellationToken ct) =>
        db.ExternalLogins.AnyAsync(e => e.AccountId == accountId && e.Provider == WcaAccountService.Provider, ct);

    private static Task<bool> IsDeactivatedAsync(IdentityDbContext db, Guid accountId, CancellationToken ct) =>
        db.Accounts.AnyAsync(a => a.Id == accountId && a.DeactivatedAt != null, ct);

    private static async Task<IResult> Reactivate(TokenBody body, EmailTokenService tokens, AccountDeactivationService deactivation, CancellationToken ct)
    {
        var token = await tokens.ConsumeAsync(body.Token, EmailTokenPurpose.ReactivateAccount, ct);
        return token is not null && await deactivation.ReactivateAsync(token.AccountId, ct)
            ? TypedResults.Ok(new StatusResponse("account_reactivated"))
            : InvalidToken();
    }

    /// <summary>
    /// "Reenviar el correo de activación" on the login page: the same e-mail + password check as the login (same failure counting,
    /// ALTCHA and lockout), then a new reactivation link when the account is deactivated.
    /// </summary>
    private static async Task<IResult> ResendReactivation(
        LoginBody body,
        HttpContext http,
        CredentialService credentials,
        LoginFailureTracker failures,
        IAltchaService altcha,
        AccountDeactivationService deactivation,
        IdentityDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var email = IdentityRules.NormalizeEmail(body?.Email);
        if (body is null || email.Length == 0 || string.IsNullOrEmpty(body.Password))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["credentials_required"] });
        }

        var key = LoginFailureTracker.Key(http.Connection.RemoteIpAddress?.ToString(), email);
        if (failures.RequiresAltcha(key) && !altcha.Verify(body.Altcha))
        {
            return Problem(401, "altcha_required", "Completa la comprobación anti-spam para continuar.");
        }

        var credential = email.Length <= IdentityRules.EmailMaxLength && body.Password.Length <= IdentityRules.PasswordMaxLength
            ? await credentials.FindByEmailAsync(email)
            : null;
        var success = false;
        if (credential is null)
        {
            credentials.BurnPasswordCheck(body.Password);
        }
        else
        {
            var passwordOk = await credentials.CheckPasswordAsync(credential, body.Password);
            var lockedOut = await credentials.IsLockedOutAsync(credential);
            success = passwordOk && !lockedOut;
            if (!passwordOk && !lockedOut)
            {
                await credentials.RegisterFailureAsync(credential);
            }
        }

        if (!success)
        {
            await audit.RecordAsync(SecurityAuditActions.LoginFailed, "account", credential?.AccountId.ToString(), null, ct);
            var count = failures.RecordFailure(key);
            return TypedResults.Problem(
                title: "Correo o contraseña incorrectos.",
                statusCode: 401,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "invalid_credentials",
                    ["altchaRequired"] = count >= LoginFailureTracker.AltchaThreshold,
                });
        }

        failures.Reset(key);
        if (!await IsDeactivatedAsync(db, credential!.AccountId, ct))
        {
            return Problem(409, "not_inactive", "Tu cuenta ya está activa: puedes iniciar sesión.");
        }

        await deactivation.SendReactivationAsync(credential.AccountId, ct);
        return TypedResults.Json(new StatusResponse("reactivation_sent"), statusCode: StatusCodes.Status202Accepted);
    }

    private static IResult InvalidToken() =>
        Problem(400, "invalid_token", "El enlace no es válido o ha caducado. Pide uno nuevo.");

    private static async Task<IResult> ForgotPassword(
        ForgotPasswordBody body,
        CredentialService credentials,
        EmailTokenService tokens,
        IdentityDbContext db,
        IdentityMailer mailer,
        AuthLinks links,
        CancellationToken ct)
    {
        var email = IdentityRules.NormalizeEmail(body.Email);
        var credential = email.Length is > 0 and <= IdentityRules.EmailMaxLength ? await credentials.FindByEmailAsync(email) : null;
        if (credential is not null && await IsWcaAccountAsync(db, credential.AccountId, ct))
        {
            // Accounts linked to the WCA have no password: a reset link would give them one. Same 202 for the caller.
            var name = await db.Accounts.Where(a => a.Id == credential.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
            mailer.Enqueue(IdentityEmails.WcaLoginHint(credential.UserName!, name, links.Login, credential.AccountId));
        }
        else if (credential is not null)
        {
            var token = await tokens.IssueAsync(credential.AccountId, EmailTokenPurpose.ResetPassword, cancellationToken: ct);
            var name = await db.Accounts.Where(a => a.Id == credential.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
            mailer.Enqueue(IdentityEmails.ResetPassword(credential.UserName!, name, links.ResetPassword(token), credential.AccountId));
        }
        else
        {
            // Comparable work for unknown e-mails: token generation and hashing.
            _ = TokenHasher.Hash(TokenHasher.Generate());
        }

        return TypedResults.Json(new StatusResponse("accepted"), statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> ResetPassword(
        ResetPasswordBody body,
        CredentialService credentials,
        EmailTokenService tokens,
        IdentityDbContext db,
        ISessionService sessions,
        IdentityMailer mailer,
        AuthLinks links,
        CancellationToken ct)
    {
        var passwordErrors = await credentials.ValidatePasswordAsync(body.NewPassword);
        if (passwordErrors.Length > 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = passwordErrors });
        }

        var token = await tokens.ConsumeAsync(body.Token, EmailTokenPurpose.ResetPassword, ct);
        var credential = token is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.AccountId == token.AccountId, ct);
        if (credential is null || await IsWcaAccountAsync(db, credential.AccountId, ct))
        {
            return InvalidToken();
        }

        credential.EmailConfirmed = true; // the mailbox proved control
        await credentials.SetPasswordAsync(credential, body.NewPassword);
        await sessions.RevokeAllExceptAsync(credential.AccountId, null, ct);
        var name = await db.Accounts.Where(a => a.Id == credential.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
        var closeToken = await tokens.IssueCloseSessionsAsync(credential.AccountId, ct);
        mailer.Enqueue(IdentityEmails.PasswordChanged(credential.UserName!, name, links.Reset, links.CloseSessions(closeToken), credential.AccountId));
        return TypedResults.Ok(new StatusResponse("password_reset"));
    }

    // ---- /api/me ---------------------------------------------------------------------------------------------------

    private static async Task<Microsoft.AspNetCore.Http.HttpResults.Ok<SessionStateResponse>> GetSession(HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller)
            || !await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == caller.AccountId && a.DeletedAt == null, ct))
        {
            return TypedResults.Ok(SessionStateResponse.Anonymous);
        }

        var roles = await AccountRoleStore.RolesAsync(db, caller.AccountId, ct);
        var actingName = caller.ActingAs is { } ward
            ? await db.Accounts.AsNoTracking().Where(a => a.Id == ward).Select(a => a.FirstName).FirstOrDefaultAsync(ct)
            : null;
        var hasWards = await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == caller.AccountId && a.HasChildren, ct)
            || await db.Guardianships.AsNoTracking()
                .AnyAsync(g => g.GuardianAccountId == caller.AccountId && g.Status == GuardianshipStatus.Active, ct);
        return TypedResults.Ok(new SessionStateResponse(true, roles.Contains(Ams.SharedKernel.Security.AdminAuth.RoleBoard), actingName, hasWards));
    }

    private static async Task<IResult> GetMe(HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == caller.Subject && a.DeletedAt == null, ct);
        return account is null ? TypedResults.Unauthorized() : TypedResults.Ok(await MeAsync(db, caller, account, ct));
    }

    private static async Task<IResult> UpdateAccount(UpdateAccountBody body, HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == caller.Subject && a.DeletedAt == null, ct);
        if (account is null)
        {
            return TypedResults.Unauthorized();
        }

        account.FirstName = body.FirstName.Trim();
        account.LastName = body.LastName.Trim();
        account.ContactEmail = string.IsNullOrWhiteSpace(body.ContactEmail) ? null : IdentityRules.NormalizeEmail(body.ContactEmail);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await MeAsync(db, caller, account, ct));
    }

    /// <summary>
    /// <c>/api/me</c> answer for <paramref name="account"/> (the subject): its own credential (none for a child without own
    /// access), the signed-in person's roles and, while acting, who the actor is.
    /// </summary>
    internal static async Task<MeResponse> MeAsync(IdentityDbContext db, Caller caller, Account account, CancellationToken ct)
    {
        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == account.Id, ct);
        var roles = await AccountRoleStore.RolesAsync(db, caller.AccountId, ct);
        ActorResponse? actor = null;
        if (caller.IsActing)
        {
            actor = await db.Accounts.AsNoTracking().Where(a => a.Id == caller.AccountId)
                .Select(a => new ActorResponse(a.Id, a.FirstName, a.LastName)).FirstAsync(ct);
        }

        var hasWards = await db.Guardianships.AsNoTracking()
            .AnyAsync(g => g.GuardianAccountId == account.Id && g.Status == GuardianshipStatus.Active, ct);
        var hasGuardians = await db.Guardianships.AsNoTracking()
            .AnyAsync(g => g.WardAccountId == account.Id && g.Status == GuardianshipStatus.Active, ct);
        return MeResponse.From(account, credential, roles, actor, hasWards, hasGuardians);
    }

    private static async Task<IResult> ChangeEmail(
        ChangeEmailBody body,
        HttpContext http,
        CredentialService credentials,
        EmailTokenService tokens,
        IdentityDbContext db,
        IdentityMailer mailer,
        AuthLinks links,
        CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var credential = await db.Credentials.FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        if (credential.PasswordHash is null && await IsWcaAccountAsync(db, credential.AccountId, ct))
        {
            return WcaAccountProblem();
        }

        if (!await credentials.CheckPasswordAsync(credential, body.Password))
        {
            await credentials.RegisterFailureAsync(credential);
            return Problem(400, "invalid_password", "La contraseña no es correcta.");
        }

        var newEmail = IdentityRules.NormalizeEmail(body.NewEmail);
        if (newEmail == credential.UserName)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["newEmail"] = ["email_unchanged"] });
        }

        var name = await db.Accounts.Where(a => a.Id == credential.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
        if (await credentials.FindByEmailAsync(newEmail) is not null)
        {
            // Same answer as success; the owner of that address is told by mail.
            mailer.Enqueue(IdentityEmails.NewEmailAlreadyUsed(newEmail));
        }
        else
        {
            var token = await tokens.IssueAsync(credential.AccountId, EmailTokenPurpose.ChangeEmail, newEmail, ct);
            mailer.Enqueue(IdentityEmails.ConfirmNewEmail(newEmail, name, links.ConfirmEmail(token), credential.AccountId));
        }

        mailer.Enqueue(IdentityEmails.EmailChangeRequested(credential.UserName!, name, links.Reset, credential.AccountId));
        return TypedResults.Json(new StatusResponse("confirmation_sent"), statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>Minimum time between two confirmation mails asked from the account (each one voids the previous link).</summary>
    internal static readonly TimeSpan ResendConfirmationCooldown = TimeSpan.FromMinutes(2);

    private static async Task<IResult> ResendConfirmation(
        HttpContext http,
        IdentityDbContext db,
        EmailTokenService tokens,
        IdentityMailer mailer,
        AuthLinks links,
        TimeProvider time,
        CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        if (credential.EmailConfirmed)
        {
            return Problem(409, "already_confirmed", "Tu correo ya está confirmado.");
        }

        var since = time.GetUtcNow() - ResendConfirmationCooldown;
        if (await db.EmailTokens.AnyAsync(t => t.AccountId == credential.AccountId && t.Purpose == EmailTokenPurpose.ConfirmEmail && t.CreatedAt > since, ct))
        {
            return Problem(429, "resend_too_soon", "Ya te hemos enviado un correo hace un momento. Espera un par de minutos antes de pedir otro.");
        }

        var name = await db.Accounts.Where(a => a.Id == credential.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
        var token = await tokens.IssueAsync(credential.AccountId, EmailTokenPurpose.ConfirmEmail, cancellationToken: ct);
        mailer.Enqueue(IdentityEmails.ConfirmEmail(credential.UserName!, name, links.ConfirmEmail(token), credential.AccountId));
        return TypedResults.Json(new StatusResponse("confirmation_sent"), statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> ChangePassword(
        ChangePasswordBody body,
        HttpContext http,
        CredentialService credentials,
        ISessionService sessions,
        SignInService signIn,
        IdentityDbContext db,
        IdentityMailer mailer,
        AuthLinks links,
        EmailTokenService tokens,
        CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var credential = await db.Credentials.FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        if (credential.PasswordHash is null && await IsWcaAccountAsync(db, credential.AccountId, ct))
        {
            return WcaAccountProblem();
        }

        if (!await credentials.CheckPasswordAsync(credential, body.CurrentPassword))
        {
            await credentials.RegisterFailureAsync(credential);
            return Problem(400, "invalid_password", "La contraseña actual no es correcta.");
        }

        var passwordErrors = await credentials.ValidatePasswordAsync(body.NewPassword);
        if (passwordErrors.Length > 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = passwordErrors });
        }

        await credentials.SetPasswordAsync(credential, body.NewPassword);
        await sessions.RevokeAllExceptAsync(credential.AccountId, caller.SessionId, ct);
        await signIn.ReissueAsync(credential, caller.SessionId);
        var name = await db.Accounts.Where(a => a.Id == credential.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
        var closeToken = await tokens.IssueCloseSessionsAsync(credential.AccountId, ct);
        mailer.Enqueue(IdentityEmails.PasswordChanged(credential.UserName!, name, links.Reset, links.CloseSessions(closeToken), credential.AccountId));
        return TypedResults.NoContent();
    }

    // ---- /api/me/2fa -------------------------------------------------------------------------------------------------

    private static async Task<ApplicationCredential?> CallerCredentialAsync(HttpContext http, IdentityDbContext db, CancellationToken ct) =>
        Caller.TryGet(http.User, out var caller) ? await db.Credentials.FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct) : null;

    private static async Task<IResult> TwoFactorStatus(HttpContext http, IdentityDbContext db, TwoFactorService twoFactor, CancellationToken ct)
    {
        var credential = await CallerCredentialAsync(http, db, ct);
        return credential is null
            ? TypedResults.Unauthorized()
            : TypedResults.Ok(new TwoFactorStatusResponse(
                credential.TwoFactorEnabled,
                credential.TwoFactorEnabled ? await twoFactor.RemainingRecoveryCodesAsync(credential.AccountId, ct) : 0));
    }

    /// <summary>Starts the setup: asks for the password (a stolen session must not be able to lock the owner out with a 2FA of its own) and returns the secret to render as a QR code.</summary>
    private static async Task<IResult> TwoFactorSetupAsync(
        TwoFactorPasswordBody body, HttpContext http, IdentityDbContext db, CredentialService credentials, TwoFactorService twoFactor, CancellationToken ct)
    {
        var credential = await CallerCredentialAsync(http, db, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!await credentials.CheckPasswordAsync(credential, body.Password))
        {
            await credentials.RegisterFailureAsync(credential);
            return Problem(400, "invalid_password", "La contraseña no es correcta.");
        }

        var setup = await twoFactor.SetupAsync(credential);
        return setup is null
            ? Problem(409, "two_factor_already_enabled", "La verificación en dos pasos ya está activada.")
            : TypedResults.Ok(new TwoFactorSetupResponse(setup.Secret, setup.OtpAuthUri));
    }

    private static async Task<IResult> TwoFactorConfirm(
        TwoFactorConfirmBody body, HttpContext http, IdentityDbContext db, TwoFactorService twoFactor, CancellationToken ct)
    {
        var credential = await CallerCredentialAsync(http, db, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        if (credential.TwoFactorEnabled)
        {
            return Problem(409, "two_factor_already_enabled", "La verificación en dos pasos ya está activada.");
        }

        if (credential.TotpSecret is null)
        {
            return Problem(409, "two_factor_not_started", "Empieza de nuevo la configuración.");
        }

        var codes = await twoFactor.ConfirmAsync(credential, body.Code, ct);
        return codes is null
            ? Problem(400, "invalid_two_factor_code", "El código no es correcto.")
            : TypedResults.Ok(new RecoveryCodesResponse(codes));
    }

    /// <summary>Password and a current code (TOTP or recovery) are checked; a wrong value counts as a failed access.</summary>
    private static async Task<IResult?> CheckPasswordAndCodeAsync(
        TwoFactorDisableBody body, ApplicationCredential credential, CredentialService credentials, TwoFactorService twoFactor, CancellationToken ct)
    {
        if (!credential.TwoFactorEnabled)
        {
            return Problem(409, "two_factor_not_enabled", "La verificación en dos pasos no está activada.");
        }

        if (!await credentials.CheckPasswordAsync(credential, body.Password))
        {
            await credentials.RegisterFailureAsync(credential);
            return Problem(400, "invalid_password", "La contraseña no es correcta.");
        }

        return await twoFactor.VerifyAsync(credential, body.Code, ct)
            ? null
            : Problem(400, "invalid_two_factor_code", "El código no es correcto.");
    }

    private static async Task<IResult> TwoFactorDisable(
        TwoFactorDisableBody body, HttpContext http, IdentityDbContext db, CredentialService credentials, TwoFactorService twoFactor, CancellationToken ct)
    {
        var credential = await CallerCredentialAsync(http, db, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        return await CheckPasswordAndCodeAsync(body, credential, credentials, twoFactor, ct)
            ?? (await twoFactor.DisableAsync(credential, ct) ? TypedResults.NoContent() : Problem(409, "concurrent_update", "Inténtalo de nuevo."));
    }

    private static async Task<IResult> TwoFactorNewRecoveryCodes(
        TwoFactorDisableBody body, HttpContext http, IdentityDbContext db, CredentialService credentials, TwoFactorService twoFactor, CancellationToken ct)
    {
        var credential = await CallerCredentialAsync(http, db, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        return await CheckPasswordAndCodeAsync(body, credential, credentials, twoFactor, ct)
            ?? TypedResults.Ok(new RecoveryCodesResponse(await twoFactor.ReplaceRecoveryCodesAsync(credential.AccountId, ct)));
    }

    private static async Task<IResult> ListSessions(HttpContext http, ISessionService sessions, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        var list = await sessions.ListAsync(caller.AccountId, ct);
        return TypedResults.Ok(list.Select(s => new SessionResponse(s.Id, s.CreatedAt, s.LastSeenAt, s.UserAgent, s.Id == caller.SessionId)));
    }

    private static async Task<IResult> RevokeOtherSessions(HttpContext http, ISessionService sessions, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        await sessions.RevokeAllExceptAsync(caller.AccountId, caller.SessionId, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RevokeSession(Guid id, HttpContext http, ISessionService sessions, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller))
        {
            return TypedResults.Unauthorized();
        }

        if (!await sessions.RevokeAsync(caller.AccountId, id, ct))
        {
            return TypedResults.NotFound();
        }

        if (id == caller.SessionId)
        {
            await http.SignOutAsync(AuthConstants.Scheme);
        }

        return TypedResults.NoContent();
    }
}

/// <summary>
/// The ids carried by the <c>ams</c> cookie claims (<c>sub</c>, <c>cid</c>, <c>sid</c>) and, while a guardian acts on a ward,
/// the ward (<c>acting_as</c>, added by the session validator). <see cref="AccountId"/> is always the own account.
/// </summary>
internal readonly record struct Caller(Guid AccountId, Guid CredentialId, Guid SessionId, Guid? ActingAs = null)
{
    /// <summary>The account being managed: the ward while acting, otherwise the own account.</summary>
    public Guid Subject => ActingAs ?? AccountId;

    public bool IsActing => ActingAs is not null;

    public static bool TryGet(System.Security.Claims.ClaimsPrincipal user, out Caller caller)
    {
        caller = default;
        if (Guid.TryParse(user.FindFirst(AuthConstants.ClaimSub)?.Value, out var account)
            && Guid.TryParse(user.FindFirst(AuthConstants.ClaimCredential)?.Value, out var credential)
            && Guid.TryParse(user.FindFirst(AuthConstants.ClaimSession)?.Value, out var session))
        {
            caller = new Caller(account, credential, session, Guid.TryParse(user.FindFirst(AuthConstants.ClaimActingAs)?.Value, out var ward) ? ward : null);
            return true;
        }

        return false;
    }
}
