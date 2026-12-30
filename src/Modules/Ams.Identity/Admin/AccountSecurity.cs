using Ams.Identity.Auth;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Outbox;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Admin;

/// <summary>Security state of an account for the board. Counters and dates only: never the secret, the codes or hashes.</summary>
internal sealed record AccountSecurityState(
    bool TwoFactorEnabled,
    bool TwoFactorPending,
    int RecoveryCodesRemaining,
    bool LockedOut,
    DateTimeOffset? LockedUntil,
    int SessionsActive,
    bool WcaLinked = false);

internal sealed record SecurityActionBody(string? Reason = null);

internal sealed record ResetTwoFactorBody(string? Reason = null, string? Confirm = null);

/// <summary>Panel: make the account with <paramref name="GuardianUsername"/> a guardian of this one.</summary>
internal sealed record AddGuardianshipBody(string? GuardianUsername = null, string? Reason = null);

internal sealed class AddGuardianshipValidator : AbstractValidator<AddGuardianshipBody>
{
    public AddGuardianshipValidator()
    {
        RuleFor(x => x.GuardianUsername).Must(u => !string.IsNullOrWhiteSpace(u) && u.Trim().Length <= 30)
            .WithErrorCode("username_required").WithMessage("username_required");
        RuleFor(x => x.Reason).Must(SecurityActionRules.ReasonValid).WithErrorCode("reason_required").WithMessage("reason_required");
    }
}

internal static class SecurityActionRules
{
    public const int ReasonMin = 3;
    public const int ReasonMax = 200;

    public static bool ReasonValid(string? reason) => reason is not null && reason.Trim().Length is >= ReasonMin and <= ReasonMax;
}

internal sealed class SecurityActionValidator : AbstractValidator<SecurityActionBody>
{
    public SecurityActionValidator() =>
        RuleFor(x => x.Reason).Must(SecurityActionRules.ReasonValid).WithErrorCode("reason_required").WithMessage("reason_required");
}

internal sealed class ResetTwoFactorValidator : AbstractValidator<ResetTwoFactorBody>
{
    public ResetTwoFactorValidator()
    {
        RuleFor(x => x.Reason).Must(SecurityActionRules.ReasonValid).WithErrorCode("reason_required").WithMessage("reason_required");
        RuleFor(x => x.Confirm).Must(c => !string.IsNullOrWhiteSpace(c) && c.Length <= 100)
            .WithErrorCode("confirmation_mismatch").WithMessage("confirmation_mismatch");
    }
}

/// <summary>
/// Board-side account security actions (panel, person file): reset two-step verification, unlock, close all sessions, unlink the
/// WCA. The endpoints
/// are board-only, CSRF-protected and need a recent sign-in; every action needs a reason and writes an audit row (action names in
/// <see cref="Actions"/>, data = reason and counts, never secrets).
/// </summary>
internal sealed class AccountSecurityService(
    IdentityDbContext db,
    CredentialService credentials,
    TwoFactorService twoFactor,
    ISessionService sessions,
    EmailTokenService tokens,
    IdentityMailer mailer,
    AuthLinks links,
    IAuditLog audit,
    TimeProvider time)
{
    internal static class Actions
    {
        public const string TwoFactorReset = "identity.security.two_factor_reset";
        public const string Unlocked = "identity.security.account_unlocked";
        public const string SessionsClosed = "identity.security.sessions_closed";
        public const string WcaUnlinked = "identity.security.wca_unlinked";
    }

    public async Task<AccountSecurityState?> GetAsync(Guid accountId, CancellationToken ct)
    {
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == accountId && a.DeletedAt == null, ct))
        {
            return null;
        }

        var now = time.GetUtcNow();
        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == accountId, ct);
        var activeSince = now - AuthConstants.RememberMe;
        var sessionsActive = await db.Sessions.CountAsync(s => s.AccountId == accountId && s.RevokedAt == null && s.LastSeenAt >= activeSince, ct);
        var enabled = credential?.TwoFactorEnabled == true;
        var locked = credential?.LockoutEnd is { } end && end > now;
        return new AccountSecurityState(
            enabled,
            !enabled && credential?.TotpSecret is not null,
            enabled ? await twoFactor.RemainingRecoveryCodesAsync(accountId, ct) : 0,
            locked,
            locked ? credential!.LockoutEnd : null,
            sessionsActive,
            await db.ExternalLogins.AnyAsync(e => e.AccountId == accountId && e.Provider == WcaAccountService.Provider, ct));
    }

    public async Task<IResult> ResetTwoFactorAsync(Guid accountId, ResetTwoFactorBody body, CancellationToken ct)
    {
        var target = await FindAsync(accountId, ct);
        if (target is null)
        {
            return AdminEndpoints.NotFound();
        }

        var (account, credential) = target.Value;
        if (!string.Equals(body.Confirm!.Trim(), account.Username, StringComparison.Ordinal))
        {
            return AuthEndpoints.Problem(400, "confirmation_mismatch", "Escribe el nombre de usuario de la cuenta para confirmar.");
        }

        if (!credential.TwoFactorEnabled && credential.TotpSecret is null)
        {
            return AuthEndpoints.Problem(409, "two_factor_not_enabled", "Esta cuenta no tiene la verificación en dos pasos activada.");
        }

        var recoveryLeft = await twoFactor.RemainingRecoveryCodesAsync(accountId, ct);
        if (!await twoFactor.DisableAsync(credential, ct))
        {
            return AuthEndpoints.Problem(409, "concurrency_conflict", "La cuenta ha cambiado mientras tanto. Inténtalo de nuevo.");
        }

        // Voids every cookie and any login ticket in flight, so nobody keeps a session that was opened with the old second factor.
        var revoked = await sessions.RevokeAllExceptAsync(accountId, null, ct);
        await credentials.RotateSecurityStampAsync(credential);

        var closeToken = await tokens.IssueCloseSessionsAsync(accountId, ct);
        mailer.Enqueue(IdentityEmails.TwoFactorReset(credential.UserName!, account.FirstName, links.CloseSessions(closeToken), accountId));

        await audit.RecordAsync(Actions.TwoFactorReset, "account", accountId.ToString(), new { reason = body.Reason!.Trim(), sessionsRevoked = revoked, recoveryCodesDiscarded = recoveryLeft }, ct);
        return TypedResults.Ok(await GetAsync(accountId, ct));
    }

    public async Task<IResult> UnlockAsync(Guid accountId, SecurityActionBody body, CancellationToken ct)
    {
        var target = await FindAsync(accountId, ct);
        if (target is null)
        {
            return AdminEndpoints.NotFound();
        }

        var credential = target.Value.Credential;
        if (!(credential.LockoutEnd is { } end && end > time.GetUtcNow()))
        {
            return AuthEndpoints.Problem(409, "not_locked", "La cuenta no está bloqueada.");
        }

        credential.AccessFailedCount = 0;
        credential.LockoutEnd = null;
        if (!(await credentials.UpdateAsync(credential)).Succeeded)
        {
            return AuthEndpoints.Problem(409, "concurrency_conflict", "La cuenta ha cambiado mientras tanto. Inténtalo de nuevo.");
        }

        await audit.RecordAsync(Actions.Unlocked, "account", accountId.ToString(), new { reason = body.Reason!.Trim() }, ct);
        return TypedResults.Ok(await GetAsync(accountId, ct));
    }

    public async Task<IResult> CloseSessionsAsync(Guid accountId, SecurityActionBody body, CancellationToken ct)
    {
        var target = await FindAsync(accountId, ct);
        if (target is null)
        {
            return AdminEndpoints.NotFound();
        }

        var revoked = await sessions.RevokeAllExceptAsync(accountId, null, ct);
        await credentials.RotateSecurityStampAsync(target.Value.Credential);
        await audit.RecordAsync(Actions.SessionsClosed, "account", accountId.ToString(), new { reason = body.Reason!.Trim(), sessionsRevoked = revoked }, ct);
        return TypedResults.Ok(await GetAsync(accountId, ct));
    }

    /// <summary>
    /// Unlinks the WCA account of any account (also a WCA sign-up, which the person cannot do alone): the external login and the
    /// WCA user id, ID and name go, every session is closed and the person is mailed a link to choose a password (a linked
    /// account has none). For a link made to the wrong WCA account, or a person who no longer wants to enter with the WCA.
    /// </summary>
    public async Task<IResult> UnlinkWcaAsync(Guid accountId, SecurityActionBody body, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, ct);
        var credential = account is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.AccountId == accountId, ct);
        if (account is null)
        {
            return AdminEndpoints.NotFound();
        }

        var login = await db.ExternalLogins.FirstOrDefaultAsync(e => e.AccountId == accountId && e.Provider == WcaAccountService.Provider, ct);
        if (login is null)
        {
            return AuthEndpoints.Problem(409, WcaErrors.NotLinked, "Esta cuenta no está vinculada a la WCA.");
        }

        var hadWcaId = account.WcaId is not null;
        db.ExternalLogins.Remove(login);
        account.WcaUserId = null;
        account.WcaId = null;
        account.WcaName = null;
        db.Set<OutboxMessage>().Add(OutboxMessage.From(new WcaUnlinked(time.GetUtcNow(), accountId)));
        await db.SaveChangesAsync(ct);

        // A child linked by its guardian has no sign-in of its own (no credential): nothing to close or mail.
        var revoked = 0;
        if (credential is not null)
        {
            revoked = await sessions.RevokeAllExceptAsync(accountId, null, ct);
            await credentials.RotateSecurityStampAsync(credential);
            mailer.Enqueue(IdentityEmails.WcaUnlinkedByBoard(credential.UserName!, account.FirstName, links.Reset, accountId));
        }
        await audit.RecordAsync(Actions.WcaUnlinked, "account", accountId.ToString(), new { reason = body.Reason!.Trim(), hadWcaId, sessionsRevoked = revoked }, ct);
        return TypedResults.Ok(await GetAsync(accountId, ct));
    }

    private async Task<(Account Account, ApplicationCredential Credential)?> FindAsync(Guid accountId, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, ct);
        var credential = account is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.AccountId == accountId, ct);
        return account is null || credential is null ? null : (account, credential);
    }
}
