using Ams.Identity.Auth;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Privacy;

/// <summary>
/// Data-subject export and erasure of the identity data (<see cref="IIdentityPrivacyApi"/>). The account row is soft-deleted
/// and anonymised rather than removed: other modules keep the id (payments, consents, audit) without any personal field.
/// </summary>
internal sealed class IdentityPrivacyService(IdentityDbContext db, ISessionService sessions, Auth.AccountDeactivationService deactivation, TimeProvider time) : IIdentityPrivacyApi
{
    public const string ErasedFirstName = "Cuenta";
    public const string ErasedLastName = "eliminada";
    public const string ErasedUsernamePrefix = "erased.";

    public async Task<IdentityPersonalData?> ExportAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == accountId, cancellationToken);
        var roles = await db.AccountRoles.AsNoTracking().Where(r => r.AccountId == accountId).OrderBy(r => r.GrantedAt).ToListAsync(cancellationToken);
        var sessionRows = await db.Sessions.AsNoTracking().Where(s => s.AccountId == accountId).OrderByDescending(s => s.LastSeenAt).Take(200).ToListAsync(cancellationToken);
        var devices = await db.KnownDevices.AsNoTracking().Where(d => d.AccountId == accountId).OrderBy(d => d.FirstSeenAt).ToListAsync(cancellationToken);
        var externals = await db.ExternalLogins.AsNoTracking().Where(e => e.AccountId == accountId).ToListAsync(cancellationToken);
        var guardianships = await db.Guardianships.AsNoTracking()
            .Where(g => g.GuardianAccountId == accountId || g.WardAccountId == accountId)
            .ToListAsync(cancellationToken);

        return new IdentityPersonalData(
            new IdentityAccountData(account.Id, account.Username, account.FirstName, account.LastName, account.BirthDate, account.ContactEmail, account.WcaId, account.Country, account.AvatarUrl, account.CreatedAt),
            credential is null
                ? null
                : new IdentityLoginData(credential.UserName ?? string.Empty, credential.EmailConfirmed, credential.PasswordHash is not null, credential.TwoFactorEnabled, credential.CreatedAt),
            [.. roles.Select(r => new IdentityRoleData(r.Role, r.GrantedAt, r.Source))],
            [.. sessionRows.Select(s => new IdentitySessionData(s.CreatedAt, s.LastSeenAt, s.UserAgent, s.RevokedAt))],
            [.. devices.Select(d => new IdentityDeviceData(d.FirstSeenAt, d.LastSeenAt, d.UserAgent))],
            [.. externals.Select(e => new IdentityExternalLoginData(e.Provider, e.CreatedAt))],
            [.. guardianships.Select(g => new IdentityGuardianshipData(
                g.GuardianAccountId == accountId ? "guardian" : "ward",
                g.Status.ToString().ToLowerInvariant(),
                g.Since,
                g.Until))]);
    }

    public async Task<IdentityErasureOutcome> EraseAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return IdentityErasureOutcome.NotFound;
        }

        if (account.DeletedAt is not null)
        {
            return IdentityErasureOutcome.AlreadyErased;
        }

        // Revoke first: this also evicts the cached "session is valid" answers, so open cookies stop working at once.
        await sessions.RevokeAllExceptAsync(accountId, exceptSessionId: null, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Sessions.Where(s => s.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.EmailTokens.Where(t => t.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.KnownDevices.Where(d => d.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.RecoveryCodes.Where(r => r.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.ExternalLogins.Where(e => e.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.AccountRoles.Where(r => r.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.Guardianships.Where(g => g.GuardianAccountId == accountId || g.WardAccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.WcaConflicts.Where(c => c.OwnerAccountId == accountId || c.AttemptedAccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.DuplicateDismissals.Where(d => d.AccountA == accountId || d.AccountB == accountId).ExecuteDeleteAsync(cancellationToken);
        await db.Credentials.Where(c => c.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);

        account.Username = ErasedUsernamePrefix + Guid.NewGuid().ToString("N")[..12];
        account.FirstName = ErasedFirstName;
        account.LastName = ErasedLastName;
        account.BirthDate = null;
        account.ContactEmail = null;
        account.WcaId = null;
        account.WcaUserId = null;
        account.Country = null;
        account.AvatarUrl = null;
        account.LastActingAccountId = null;
        account.HasChildren = false;
        account.DeletedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return IdentityErasureOutcome.Erased;
    }

    public async Task<IReadOnlyDictionary<Guid, AccountPrivacyState>> GetPrivacyStatesAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        if (accountIds.Count == 0)
        {
            return new Dictionary<Guid, AccountPrivacyState>();
        }

        var ids = accountIds.ToArray();
        var accounts = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.CreatedAt, a.DeletedAt, a.DeactivatedAt, a.ReactivatedAt }).ToListAsync(cancellationToken);
        var withRoles = (await db.AccountRoles.AsNoTracking().Where(r => ids.Contains(r.AccountId)).Select(r => r.AccountId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var lastSeen = (await db.Sessions.AsNoTracking()
                .Where(s => ids.Contains(s.AccountId))
                .GroupBy(s => s.AccountId)
                .Select(g => new { AccountId = g.Key, Last = g.Max(s => s.LastSeenAt) })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.AccountId, x => x.Last);

        return accounts.ToDictionary(
            a => a.Id,
            a => new AccountPrivacyState(
                a.Id,
                a.DeletedAt is not null,
                withRoles.Contains(a.Id),
                a.CreatedAt,
                Latest(lastSeen.TryGetValue(a.Id, out var last) ? last : null, a.ReactivatedAt),
                a.DeactivatedAt is not null));
    }

    public async Task<IReadOnlyList<Guid>> FindInactiveAccountsAsync(DateTimeOffset inactiveSince, int limit, CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return [];
        }

        return await db.Accounts.AsNoTracking()
            .Where(a => a.DeletedAt == null
                && a.CreatedAt < inactiveSince
                && (a.ReactivatedAt == null || a.ReactivatedAt < inactiveSince)
                && !db.AccountRoles.Any(r => r.AccountId == a.Id)
                && !db.Sessions.Any(s => s.AccountId == a.Id && s.LastSeenAt >= inactiveSince)
                // A child account is used by its guardians (it may have no sign-in of its own): never inactive while tutored.
                && !db.Guardianships.Any(g => g.WardAccountId == a.Id && g.Status == GuardianshipStatus.Active))
            .OrderBy(a => a.CreatedAt)
            .Select(a => a.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public Task<bool> DeactivateForInactivityAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        deactivation.DeactivateAsync(accountId, cancellationToken);

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : (a > b ? a : b);
}
