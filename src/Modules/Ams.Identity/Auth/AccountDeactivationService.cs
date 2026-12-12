using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Auth;

/// <summary>
/// Deactivation for inactivity (board decision 2026-12-12): a non-member account a year without signing in is warned by the
/// retention job (Membership); 30 days later, if the person did not come back, it is deactivated here: sessions closed, sign-in
/// refused with <c>account_inactive</c>, and an e-mail with a reactivation link (7 days; a new one can be asked from the login
/// page with the password). Reactivating counts as activity, so the inactivity clock starts again.
/// </summary>
internal sealed class AccountDeactivationService(
    IdentityDbContext db,
    ISessionService sessions,
    EmailTokenService tokens,
    IdentityMailer mailer,
    AuthLinks links,
    IAuditLog audit,
    TimeProvider time)
{
    public const string DeactivatedAction = "account.deactivated";

    public const string ReactivatedAction = "account.reactivated";

    /// <summary>True when the account was deactivated now (false: unknown, erased or already deactivated).</summary>
    public async Task<bool> DeactivateAsync(Guid accountId, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null && a.DeactivatedAt == null, ct);
        if (account is null)
        {
            return false;
        }

        account.DeactivatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await sessions.RevokeAllExceptAsync(accountId, exceptSessionId: null, ct);
        await audit.RecordAsync(DeactivatedAction, "account", accountId.ToString(), new { reason = "inactivity" }, ct);
        await SendReactivationAsync(accountId, ct);
        return true;
    }

    /// <summary>Mails a new reactivation link to the login e-mail (voids the previous link).</summary>
    public async Task SendReactivationAsync(Guid accountId, CancellationToken ct)
    {
        var target = await db.Credentials.AsNoTracking()
            .Where(c => c.AccountId == accountId)
            .Join(db.Accounts, c => c.AccountId, a => a.Id, (c, a) => new { c.UserName, a.FirstName })
            .FirstOrDefaultAsync(ct);
        if (target?.UserName is not { Length: > 0 } email)
        {
            return;
        }

        var token = await tokens.IssueReactivationAsync(accountId, ct);
        mailer.Enqueue(IdentityEmails.AccountDeactivated(email, target.FirstName, links.Reactivate(token), accountId));
    }

    /// <summary>Clears the deactivation and records the reactivation as activity. False when the account does not exist.</summary>
    public async Task<bool> ReactivateAsync(Guid accountId, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, ct);
        if (account is null)
        {
            return false;
        }

        var wasDeactivated = account.DeactivatedAt is not null;
        account.DeactivatedAt = null;
        account.ReactivatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (wasDeactivated)
        {
            await audit.RecordAsync(ReactivatedAction, "account", accountId.ToString(), null, ct);
        }

        return true;
    }
}
