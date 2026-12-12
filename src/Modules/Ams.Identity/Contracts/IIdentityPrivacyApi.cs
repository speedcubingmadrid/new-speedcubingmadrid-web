using Ams.SharedKernel.Security;

namespace Ams.Identity.Contracts;

/// <summary>Everything Identity holds about one account, for the data-subject export ("Mis datos"). Personal data: never log it.</summary>
public sealed record IdentityPersonalData(
    IdentityAccountData Account,
    IdentityLoginData? Login,
    IReadOnlyList<IdentityRoleData> Roles,
    IReadOnlyList<IdentitySessionData> Sessions,
    IReadOnlyList<IdentityDeviceData> Devices,
    IReadOnlyList<IdentityExternalLoginData> ExternalLogins,
    IReadOnlyList<IdentityGuardianshipData> Guardianships);

public sealed record IdentityAccountData(
    Guid AccountId,
    string Username,
    [property: Sensitive] string FirstName,
    [property: Sensitive] string LastName,
    [property: Sensitive] DateOnly? BirthDate,
    [property: Sensitive] string? ContactEmail,
    string? WcaId,
    string? Country,
    string? AvatarUrl,
    DateTimeOffset CreatedAt);

/// <summary>Sign-in method of the account. Secrets (password hash, TOTP secret, tokens) are never exported.</summary>
public sealed record IdentityLoginData([property: Sensitive] string LoginEmail, bool EmailConfirmed, bool HasPassword, bool TwoFactorEnabled, DateTimeOffset CreatedAt);

public sealed record IdentityRoleData(string Role, DateTimeOffset GrantedAt, string Source);

/// <summary>A browser login. The client IP is stored only as a hash and is not exported.</summary>
public sealed record IdentitySessionData(DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, string? UserAgent, DateTimeOffset? RevokedAt);

public sealed record IdentityDeviceData(DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, string? UserAgent);

public sealed record IdentityExternalLoginData(string Provider, DateTimeOffset CreatedAt);

/// <param name="Relation"><c>guardian</c> (the account guards someone) or <c>ward</c> (someone guards the account).</param>
public sealed record IdentityGuardianshipData(string Relation, string Status, DateTimeOffset Since, DateTimeOffset? Until);

public enum IdentityErasureOutcome
{
    /// <summary>The account was anonymised now.</summary>
    Erased,

    /// <summary>It was anonymised before; nothing changed.</summary>
    AlreadyErased,

    NotFound,
}

/// <summary>What the retention jobs need to know about an account before they touch it.</summary>
/// <param name="HasRoles">The account has a web role (board / content editor): never removed by a job.</param>
/// <param name="LastSignInAt">Last activity of any session or last reactivation by the e-mail link, or null when there is none.</param>
/// <param name="IsDeactivated">Deactivated for inactivity (cannot sign in until reactivated).</param>
public sealed record AccountPrivacyState(Guid AccountId, bool IsErased, bool HasRoles, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt, bool IsDeactivated = false);

/// <summary>Data-protection surface of Identity (GDPR export and erasure, retention). Used by Membership, which orchestrates the cross-module flows.</summary>
public interface IIdentityPrivacyApi
{
    /// <summary>All identity data of the account, or null when it does not exist or was already erased.</summary>
    Task<IdentityPersonalData?> ExportAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Anonymises the account: names, birth date, e-mail, WCA link and avatar are removed, the username becomes a random
    /// <c>erased.xxxx</c>, sessions are revoked and deleted, credentials, tokens, devices, roles, external logins and
    /// guardianships are deleted, and the row is kept (soft-deleted) so ids in other modules stay valid. Idempotent.
    /// </summary>
    Task<IdentityErasureOutcome> EraseAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, AccountPrivacyState>> GetPrivacyStatesAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Not-erased accounts without web roles created before <paramref name="inactiveSince"/> whose last session activity is
    /// also before it (or that never signed in), oldest first.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindInactiveAccountsAsync(DateTimeOffset inactiveSince, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deactivates an account for inactivity: sessions closed, sign-in refused until the person uses the reactivation link mailed
    /// now (board decision 2026-12-12). False when it was already deactivated, erased or does not exist.
    /// </summary>
    Task<bool> DeactivateForInactivityAsync(Guid accountId, CancellationToken cancellationToken = default);
}
