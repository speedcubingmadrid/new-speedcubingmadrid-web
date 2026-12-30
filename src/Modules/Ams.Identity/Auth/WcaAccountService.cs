using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Outbox;
using Ams.Wca;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Ams.Identity.Auth;

/// <summary>Error codes of the WCA flows, sent to the web as <c>?wca_error=</c> (callback) or as the problem <c>code</c> (JSON endpoints).</summary>
internal static class WcaErrors
{
    public const string Cancelled = "cancelled";
    public const string Failed = "failed";
    public const string Unavailable = "unavailable";
    public const string WcaIdTaken = "wca_id_taken";
    public const string WcaIdHasAccount = "wca_id_has_account";
    public const string WcaAccountTaken = "wca_account_taken";
    public const string WcaIdMismatch = "wca_id_mismatch";
    public const string AccountInactive = "account_inactive";
    public const string SessionChanged = "session_changed";
    public const string AlreadyLinked = "wca_already_linked";
    public const string SignupExpired = "wca_signup_expired";
    public const string LinkExpired = "wca_link_expired";
    public const string NotLinked = "wca_not_linked";
    public const string UnlinkNotAllowed = "wca_unlink_not_allowed";
    public const string NotActing = "not_acting";
    public const string WardHasOwnAccess = "has_own_access";

    /// <summary>WCA sign-in of a child account linked by its guardian, without own access yet.</summary>
    public const string NoOwnAccess = "wca_no_own_access";
}

internal enum WcaLoginResult
{
    SignedIn,
    NeedsSignup,
    Refused,
}

internal sealed record WcaLoginOutcome(WcaLoginResult Result, string? Error = null);

internal enum WcaRegisterResult
{
    /// <summary>Account created (the confirmation mail is queued).</summary>
    Created,

    /// <summary>The e-mail already had an account; its owner was mailed. Answered like <see cref="Created"/> (Q-001).</summary>
    PendingConfirmation,
    Conflict,
}

internal sealed record WcaRegisterOutcome(WcaRegisterResult Result, string? Error = null, Guid? AccountId = null);

/// <summary>
/// The account side of the WCA sign-in (phase 1, <c>docs/technical/identity.md</c> "WCA account"): sign in with a linked WCA account,
/// sign up from a WCA account, link the WCA to a password account (which then loses its password, 2FA and recovery codes: it
/// signs in only with the WCA), unlink it again (choosing a new password), and the board mail when a WCA ID or WCA account is already on another account.
/// The WCA access token is used once by <see cref="IWcaOAuthClient"/> and never stored; only the WCA user id, WCA ID, name and
/// country are kept.
/// </summary>
internal sealed partial class WcaAccountService(
    IdentityDbContext db,
    CredentialService credentials,
    UsernameAllocator usernames,
    SignInService signIn,
    ISessionService sessions,
    EmailTokenService tokens,
    IdentityMailer mailer,
    AuthLinks links,
    IAuditLog audit,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<WcaAccountService> logger)
{
    public const string Provider = "wca";

    public static string Key(int wcaUserId) => wcaUserId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Signs in the account linked to <paramref name="person"/>, or says a sign-up is needed (no account yet).</summary>
    public async Task<WcaLoginOutcome> LoginAsync(WcaPerson person, CancellationToken ct)
    {
        var key = Key(person.UserId);
        var accountId = await db.ExternalLogins.AsNoTracking()
            .Where(e => e.Provider == Provider && e.ProviderKey == key)
            .Select(e => (Guid?)e.AccountId)
            .FirstOrDefaultAsync(ct);
        if (accountId is null)
        {
            if (person.WcaId is { } wcaId && await WcaIdOwnerAsync(wcaId, exceptAccountId: null, ct) is { } owner)
            {
                return new WcaLoginOutcome(WcaLoginResult.Refused, await SignupConflictAsync(person, owner, ct));
            }

            return new WcaLoginOutcome(WcaLoginResult.NeedsSignup);
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, ct);
        var credential = account is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.AccountId == account.Id, ct);
        if (account is null)
        {
            return new WcaLoginOutcome(WcaLoginResult.Refused, WcaErrors.Failed);
        }

        if (credential is null)
        {
            // A child account whose guardian linked the WCA: it signs in only once a guardian gives it own access.
            return new WcaLoginOutcome(WcaLoginResult.Refused, WcaErrors.NoOwnAccess);
        }

        if (account.DeactivatedAt is not null)
        {
            return new WcaLoginOutcome(WcaLoginResult.Refused, WcaErrors.AccountInactive);
        }

        // The WCA assigned an ID since the last sign-in (the nightly check may not have run yet).
        if (account.WcaId is null && person.WcaId is { } newId && await WcaIdOwnerAsync(newId, account.Id, ct) is null)
        {
            account.WcaId = newId;
            db.Set<OutboxMessage>().Add(OutboxMessage.From(new WcaLinked(time.GetUtcNow(), account.Id, newId)));
        }

        account.Country ??= person.CountryIso2;
        account.WcaName = WcaNameOf(person);
        await db.SaveChangesAsync(ct);
        await signIn.SignInAsync(credential, rememberMe: false, ct);
        return new WcaLoginOutcome(WcaLoginResult.SignedIn);
    }

    /// <summary>
    /// Creates the account of a WCA sign-up with the e-mail the person typed (no password: it signs in with the WCA). An e-mail that
    /// already has an account only mails its owner, and the answer is the same (Q-001).
    /// </summary>
    public async Task<WcaRegisterOutcome> RegisterAsync(WcaSignup signup, string firstName, string lastName, string email, CancellationToken ct)
    {
        var key = Key(signup.UserId);
        if (await db.ExternalLogins.AnyAsync(e => e.Provider == Provider && e.ProviderKey == key, ct))
        {
            return new WcaRegisterOutcome(WcaRegisterResult.Conflict, WcaErrors.AlreadyLinked);
        }

        var person = new WcaPerson(signup.UserId, signup.WcaId, signup.Name, signup.CountryIso2);
        if (signup.WcaId is { } wcaId && await WcaIdOwnerAsync(wcaId, exceptAccountId: null, ct) is { } owner)
        {
            return new WcaRegisterOutcome(WcaRegisterResult.Conflict, await SignupConflictAsync(person, owner, ct));
        }

        var existing = await credentials.FindByEmailAsync(email);
        if (existing is not null)
        {
            var existingName = await db.Accounts.Where(a => a.Id == existing.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(ct);
            mailer.Enqueue(IdentityEmails.WcaEmailRegistered(existing.UserName!, existingName, links.Login, existing.AccountId));
            return new WcaRegisterOutcome(WcaRegisterResult.PendingConfirmation);
        }

        var account = await usernames.CreateAccountAsync(firstName, lastName, contactEmail: email, cancellationToken: ct);
        var now = time.GetUtcNow();
        try
        {
            account.WcaUserId = signup.UserId;
            account.WcaId = signup.WcaId;
            account.Country = signup.CountryIso2;
            account.WcaName = WcaNameOf(person);
            db.ExternalLogins.Add(new ExternalLogin { Id = Guid.CreateVersion7(), AccountId = account.Id, Provider = Provider, ProviderKey = key, HadPassword = false, CreatedAt = now });
            db.Set<OutboxMessage>().Add(OutboxMessage.From(signup.WcaId is { } id
                ? new WcaLinked(now, account.Id, id)
                : new WcaAccountLinked(now, account.Id, signup.UserId)));
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Lost a race for the WCA account or WCA ID: remove the half-made account.
            db.ChangeTracker.Clear();
            await db.Accounts.Where(a => a.Id == account.Id).ExecuteDeleteAsync(ct);
            return new WcaRegisterOutcome(WcaRegisterResult.Conflict, WcaErrors.WcaAccountTaken);
        }

        var credential = new ApplicationCredential { AccountId = account.Id, UserName = email, CreatedAt = now };
        var created = await credentials.CreateAsync(credential);
        if (!created.Succeeded)
        {
            // Same e-mail registered meanwhile: answer as for an existing e-mail.
            db.ChangeTracker.Clear();
            await db.ExternalLogins.Where(x => x.AccountId == account.Id).ExecuteDeleteAsync(ct);
            await db.Accounts.Where(a => a.Id == account.Id).ExecuteDeleteAsync(ct);
            return new WcaRegisterOutcome(WcaRegisterResult.PendingConfirmation);
        }

        var token = await tokens.IssueAsync(account.Id, EmailTokenPurpose.ConfirmEmail, cancellationToken: ct);
        mailer.Enqueue(IdentityEmails.ConfirmEmail(email, account.FirstName, links.ConfirmEmail(token), account.Id));
        await audit.RecordAsync(IdentityAuditActions.WcaSignup, "account", account.Id.ToString(), new { hasWcaId = signup.WcaId is not null }, ct);
        return new WcaRegisterOutcome(WcaRegisterResult.Created, AccountId: account.Id);
    }

    /// <summary>
    /// Links <paramref name="person"/> to the signed-in account that started the flow. From then on the account signs in only with
    /// the WCA: password, 2FA, recovery codes and pending reset links are removed, the other sessions are closed and the current
    /// cookie is re-issued with the new security stamp. Null on success, otherwise the error code.
    /// </summary>
    public async Task<string?> LinkAsync(WcaPerson person, Caller caller, string expectedStamp, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == caller.AccountId && a.DeletedAt == null, ct);
        var credential = account is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (account is null || credential is null || credential.SecurityStamp != expectedStamp)
        {
            return WcaErrors.SessionChanged;
        }

        var key = Key(person.UserId);
        var linkedTo = await db.ExternalLogins.AsNoTracking()
            .Where(e => e.Provider == Provider && e.ProviderKey == key)
            .Select(e => (Guid?)e.AccountId)
            .FirstOrDefaultAsync(ct);
        if (linkedTo == account.Id)
        {
            return null; // already done (a repeated callback)
        }

        if (linkedTo is { } other || await db.ExternalLogins.AnyAsync(e => e.AccountId == account.Id && e.Provider == Provider, ct))
        {
            await ReportConflictAsync("link", person, account.Id, linkedTo ?? account.Id, ct);
            return linkedTo is null ? WcaErrors.AlreadyLinked : WcaErrors.WcaAccountTaken;
        }

        if (person.WcaId is { } wcaId && await WcaIdOwnerAsync(wcaId, account.Id, ct) is { } owner)
        {
            await ReportConflictAsync("link", person, account.Id, owner, ct);
            return WcaErrors.WcaIdTaken;
        }

        // A WCA ID typed by the board that is not the one of this WCA account: someone must look at it.
        if (account.WcaId is { } current && current != person.WcaId)
        {
            await ReportConflictAsync("mismatch", person, account.Id, account.Id, ct);
            return WcaErrors.WcaIdMismatch;
        }

        var now = time.GetUtcNow();
        account.WcaUserId = person.UserId;
        account.WcaId = person.WcaId;
        account.Country ??= person.CountryIso2;
        account.WcaName = WcaNameOf(person);
        db.ExternalLogins.Add(new ExternalLogin
        {
            Id = Guid.CreateVersion7(),
            AccountId = account.Id,
            Provider = Provider,
            ProviderKey = key,
            HadPassword = credential.PasswordHash is not null,
            CreatedAt = now,
        });
        db.Set<OutboxMessage>().Add(OutboxMessage.From(person.WcaId is { } id
            ? new WcaLinked(now, account.Id, id)
            : new WcaAccountLinked(now, account.Id, person.UserId)));

        credential.PasswordHash = null;
        credential.TwoFactorEnabled = false;
        credential.TotpSecret = null;
        credential.TotpLastStep = null;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.RecoveryCodes.Where(r => r.AccountId == account.Id).ExecuteDeleteAsync(ct);
            await db.EmailTokens
                .Where(t => t.AccountId == account.Id && t.UsedAt == null && t.Purpose == EmailTokenPurpose.ResetPassword)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                return WcaErrors.WcaAccountTaken;
            }
        }

        await credentials.RotateSecurityStampAsync(credential);
        await sessions.RevokeAllExceptAsync(account.Id, caller.SessionId, ct);
        await signIn.ReissueAsync(credential, caller.SessionId);
        await audit.RecordAsync(IdentityAuditActions.WcaLinked, "account", account.Id.ToString(), new { hasWcaId = person.WcaId is not null }, ct);

        var closeToken = await tokens.IssueCloseSessionsAsync(account.Id, ct);
        mailer.Enqueue(IdentityEmails.WcaLinked(credential.UserName!, account.FirstName, person.WcaId, links.CloseSessions(closeToken), account.Id));
        return null;
    }

    /// <summary>
    /// A guardian acting on <paramref name="wardId"/> links <paramref name="person"/> to the child's account. Only for a child
    /// without own access (nothing about sign-in changes: no credential, password or session is touched). The guardian's
    /// security stamp must be the one of the flow. Same conflict checks as <see cref="LinkAsync"/>. Null on success.
    /// </summary>
    public async Task<string?> LinkWardAsync(WcaPerson person, Caller guardian, Guid wardId, string expectedStamp, CancellationToken ct)
    {
        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.Id == guardian.CredentialId, ct);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == wardId && a.DeletedAt == null, ct);
        if (credential is null || credential.SecurityStamp != expectedStamp || account is null || guardian.ActingAs != wardId)
        {
            return WcaErrors.SessionChanged;
        }

        if (await db.Credentials.AnyAsync(c => c.AccountId == wardId, ct))
        {
            return WcaErrors.WardHasOwnAccess;
        }

        var key = Key(person.UserId);
        var linkedTo = await db.ExternalLogins.AsNoTracking()
            .Where(e => e.Provider == Provider && e.ProviderKey == key)
            .Select(e => (Guid?)e.AccountId)
            .FirstOrDefaultAsync(ct);
        if (linkedTo == wardId)
        {
            return null;
        }

        if (linkedTo is not null || await db.ExternalLogins.AnyAsync(e => e.AccountId == wardId && e.Provider == Provider, ct))
        {
            await ReportConflictAsync("link", person, wardId, linkedTo ?? wardId, ct);
            return linkedTo is null ? WcaErrors.AlreadyLinked : WcaErrors.WcaAccountTaken;
        }

        if (person.WcaId is { } wcaId && await WcaIdOwnerAsync(wcaId, wardId, ct) is { } owner)
        {
            await ReportConflictAsync("link", person, wardId, owner, ct);
            return WcaErrors.WcaIdTaken;
        }

        if (account.WcaId is { } current && current != person.WcaId)
        {
            await ReportConflictAsync("mismatch", person, wardId, wardId, ct);
            return WcaErrors.WcaIdMismatch;
        }

        var now = time.GetUtcNow();
        account.WcaUserId = person.UserId;
        account.WcaId = person.WcaId;
        account.Country ??= person.CountryIso2;
        account.WcaName = WcaNameOf(person);
        db.ExternalLogins.Add(new ExternalLogin
        {
            Id = Guid.CreateVersion7(),
            AccountId = wardId,
            Provider = Provider,
            ProviderKey = key,
            HadPassword = false,
            CreatedAt = now,
        });
        db.Set<OutboxMessage>().Add(OutboxMessage.From(person.WcaId is { } id
            ? new WcaLinked(now, wardId, id)
            : new WcaAccountLinked(now, wardId, person.UserId)));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return WcaErrors.WcaAccountTaken;
        }

        await audit.RecordAsync(IdentityAuditActions.WcaLinked, "account", wardId.ToString(), new { hasWcaId = person.WcaId is not null, byGuardian = guardian.AccountId }, ct);
        return null;
    }

    /// <summary>
    /// Unlinks the WCA account of the signed-in account and gives it back an e-mail + password sign-in with
    /// <paramref name="newPassword"/> (already validated). Only for accounts that had a password before the link (a WCA sign-up has
    /// nothing to fall back to). The WCA ID goes too (it may belong to the wrong WCA account). The other sessions are closed, the
    /// current cookie is re-issued and the person is mailed. Null on success, otherwise the error code.
    /// </summary>
    public async Task<string?> UnlinkAsync(Caller caller, string newPassword, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == caller.AccountId && a.DeletedAt == null, ct);
        var credential = account is null ? null : await db.Credentials.FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (account is null || credential is null)
        {
            return WcaErrors.SessionChanged;
        }

        var login = await db.ExternalLogins.FirstOrDefaultAsync(e => e.AccountId == account.Id && e.Provider == Provider, ct);
        if (login is null)
        {
            return WcaErrors.NotLinked;
        }

        if (!login.HadPassword)
        {
            return WcaErrors.UnlinkNotAllowed;
        }

        var hadWcaId = account.WcaId is not null;
        db.ExternalLogins.Remove(login);
        account.WcaUserId = null;
        account.WcaId = null;
        account.WcaName = null;
        db.Set<OutboxMessage>().Add(OutboxMessage.From(new WcaUnlinked(time.GetUtcNow(), account.Id)));
        await db.SaveChangesAsync(ct);

        await credentials.SetPasswordAsync(credential, newPassword); // also rotates the security stamp
        await sessions.RevokeAllExceptAsync(account.Id, caller.SessionId, ct);
        await signIn.ReissueAsync(credential, caller.SessionId);
        await audit.RecordAsync(IdentityAuditActions.WcaUnlinked, "account", account.Id.ToString(), new { hadWcaId }, ct);

        var closeToken = await tokens.IssueCloseSessionsAsync(account.Id, ct);
        mailer.Enqueue(IdentityEmails.WcaUnlinked(credential.UserName!, account.FirstName, links.Reset, links.CloseSessions(closeToken), account.Id));
        return null;
    }

    private static string? WcaNameOf(WcaPerson person) =>
        string.IsNullOrWhiteSpace(person.Name) ? null : person.Name.Trim() is { Length: > 200 } n ? n[..200] : person.Name.Trim();

    /// <summary>"Lucía García López" → ("Lucía", "García López"): a first guess the person corrects on the sign-up form.</summary>
    public static (string FirstName, string LastName) SplitName(string name)
    {
        var parts = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var first = parts.Length > 0 ? parts[0] : string.Empty;
        var last = parts.Length > 1 ? string.Join(' ', parts[1..]) : string.Empty;
        return (Cap(first), Cap(last));

        static string Cap(string s) => s.Length > 60 ? s[..60] : s;
    }

    /// <summary>
    /// A WCA sign-in without linked account whose WCA ID is already on an account. If that account is not linked to any WCA
    /// account, it is most likely the person's own password account (the board typed the WCA ID): tell them to sign in and
    /// link (the WCA ID is public and they just proved they own it, so this reveals nothing). Otherwise it is a real conflict
    /// for the board.
    /// </summary>
    private async Task<string> SignupConflictAsync(WcaPerson person, Guid owner, CancellationToken ct)
    {
        if (!await db.ExternalLogins.AnyAsync(e => e.AccountId == owner && e.Provider == Provider, ct))
        {
            return WcaErrors.WcaIdHasAccount;
        }

        await ReportConflictAsync("signup", person, attemptedAccountId: null, owner, ct);
        return WcaErrors.WcaIdTaken;
    }

    private async Task<Guid?> WcaIdOwnerAsync(string wcaId, Guid? exceptAccountId, CancellationToken ct) =>
        await db.Accounts.AsNoTracking()
            .Where(a => a.WcaId == wcaId && a.Id != exceptAccountId)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>Board mail "WCA ID ya vinculado" + audit. Usernames only: no e-mails or names of either account in the mail.</summary>
    public async Task ReportConflictAsync(string kind, WcaPerson person, Guid? attemptedAccountId, Guid ownerAccountId, CancellationToken ct)
    {
        await audit.RecordAsync(IdentityAuditActions.WcaConflict, "account", ownerAccountId.ToString(), new { kind, attempted = attemptedAccountId }, ct);

        // Pending in the panel home until reviewed. Plain SQL: it must not save other tracked changes of the caller, and the
        // same unreviewed conflict (e.g. found again by the nightly job) is stored once.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO identity.wca_conflicts (id, kind, wca_id, owner_account_id, attempted_account_id, created_at)
            SELECT {Guid.CreateVersion7()}, {kind}, {person.WcaId}::varchar, {ownerAccountId}, {attemptedAccountId}::uuid, {time.GetUtcNow()}
            WHERE NOT EXISTS (
                SELECT 1 FROM identity.wca_conflicts
                WHERE reviewed_at IS NULL AND kind = {kind} AND owner_account_id = {ownerAccountId}
                  AND attempted_account_id IS NOT DISTINCT FROM {attemptedAccountId}::uuid
                  AND wca_id IS NOT DISTINCT FROM {person.WcaId}::varchar)
            """,
            ct);
        var ids = new[] { attemptedAccountId, ownerAccountId }.OfType<Guid>().Distinct().ToArray();
        var names = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Username, ct);
        var board = configuration["Membership:BoardEmail"] is { Length: > 0 } m ? m : configuration["Alerts:BoardEmail"];
        if (string.IsNullOrWhiteSpace(board))
        {
            LogNoBoardEmail(logger);
            return;
        }

        mailer.Enqueue(IdentityEmails.WcaConflictBoard(
            board,
            kind,
            person.WcaId,
            Key(person.UserId),
            attemptedAccountId is { } a && names.TryGetValue(a, out var attempted) ? attempted : null,
            names.TryGetValue(ownerAccountId, out var ownerName) ? ownerName : null,
            links.AdminPeople));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "WCA conflict not mailed: Membership:BoardEmail / Alerts:BoardEmail is not configured")]
    private static partial void LogNoBoardEmail(ILogger logger);
}

/// <summary>Audit action names of the WCA account flows.</summary>
internal static class IdentityAuditActions
{
    public const string WcaLinked = "identity.wca_linked";
    public const string WcaUnlinked = "identity.wca_unlinked";
    public const string WcaSignup = "identity.wca_signup";
    public const string WcaConflict = "identity.wca_conflict";
    public const string WcaIdAssigned = "identity.wca_id_assigned";
}
