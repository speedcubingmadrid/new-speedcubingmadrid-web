using Microsoft.AspNetCore.Identity;

namespace Ams.Identity.Infrastructure;

/// <summary>One per person (identity.accounts). Credentials, WCA login and guardianships hang off it.</summary>
internal sealed class Account
{
    public Guid Id { get; set; }

    /// <summary>Fixed after creation, unique, <c>^[a-z0-9._]{3,30}$</c>.</summary>
    public string Username { get; set; } = string.Empty;

    public string FirstName { get; set; } = string.Empty;

    public string LastName { get; set; } = string.Empty;

    /// <summary>Encrypted at rest (purpose <c>Ams.Identity.accounts.birth_date</c>). Null until the profile is completed.</summary>
    public DateOnly? BirthDate { get; set; }

    public string? ContactEmail { get; set; }

    public string? WcaId { get; set; }

    public int? WcaUserId { get; set; }

    /// <summary>Name on the linked WCA account (refreshed at each WCA sign-in), shown in "Mi cuenta" so the person sees which WCA account it is.</summary>
    public string? WcaName { get; set; }

    public string? Country { get; set; }

    public string? AvatarUrl { get; set; }

    public Guid? LastActingAccountId { get; set; }

    /// <summary>
    /// "Tengo hijos" in Mi cuenta > Datos: shows the "Hijos y tutores" section. Set automatically when the account becomes
    /// a guardian; cannot be cleared while it has active wards.
    /// </summary>
    public bool HasChildren { get; set; }

    /// <summary>
    /// «Todavía no he competido» pressed in "Mi cuenta": the WCA notice stays hidden until a Madrid competition ends after this moment.
    /// </summary>
    public DateTimeOffset? WcaNotYetAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Deactivated for inactivity (a year without signing in, 30 days after the notice): cannot sign in until reactivated by the e-mail link.</summary>
    public DateTimeOffset? DeactivatedAt { get; set; }

    /// <summary>Last reactivation by the e-mail link: counts as activity for the inactivity rules.</summary>
    public DateTimeOffset? ReactivatedAt { get; set; }

    /// <summary>PostgreSQL <c>xmin</c> system column: optimistic concurrency for admin edits (sent to clients as <c>version</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>
/// The account's own way to sign in (identity.credentials). <c>UserName</c> is the login e-mail (lower-case);
/// <c>Email</c> and <c>NormalizedEmail</c> are aliases of it, so there is a single unique e-mail column.
/// </summary>
internal sealed class ApplicationCredential : IdentityUser<Guid>
{
    /// <summary><c>IdentityUser&lt;Guid&gt;</c> leaves <c>Id</c> empty; generate a time-ordered v7 id.</summary>
    public ApplicationCredential() => Id = Guid.CreateVersion7();

    public Guid AccountId { get; set; }

    /// <summary>
    /// Base32 TOTP secret, encrypted at rest (purpose <c>Ams.Identity.credentials.totp_secret</c>). Set at <c>/api/me/2fa/setup</c>;
    /// it only counts once <c>TwoFactorEnabled</c> is true (after the confirmation code).
    /// </summary>
    public string? TotpSecret { get; set; }

    /// <summary>Time step (RFC 6238 counter) of the last accepted code: a code can only be used once.</summary>
    public long? TotpLastStep { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public override string? Email
    {
        get => UserName;
        set => UserName = value;
    }

    public override string? NormalizedEmail
    {
        get => NormalizedUserName;
        set => NormalizedUserName = value;
    }
}

/// <summary>A browser/device login (identity.sessions); the cookie carries its id.</summary>
internal sealed class Session
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public Guid CredentialId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>Hash of the client IP (never the raw address).</summary>
    public string? IpHash { get; set; }

    public string? UserAgent { get; set; }

    public string? DeviceId { get; set; }

    /// <summary>The ward this session acts on (a guardian switched to a child's account), or null for the own account.</summary>
    public Guid? ActingAsAccountId { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>Login through an external provider (phase 1: <c>wca</c>). Empty for now.</summary>
internal sealed class ExternalLogin
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string Provider { get; set; } = string.Empty;

    public string ProviderKey { get; set; } = string.Empty;

    /// <summary>The account had an e-mail + password sign-in before this link (false for a WCA sign-up): only then can it be unlinked.</summary>
    public bool HadPassword { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal enum GuardianshipStatus
{
    Invited,
    Active,
    Ended,
}

/// <summary>
/// Guardian to ward link (phase 1b): both sides are real accounts. Invitations of a second guardian are e-mail tokens
/// (<see cref="EmailTokenPurpose.GuardianInvite"/>), so <see cref="GuardianshipStatus.Invited"/> is not used.
/// </summary>
internal sealed class Guardianship
{
    public Guid Id { get; set; }

    public Guid GuardianAccountId { get; set; }

    public Guid WardAccountId { get; set; }

    public GuardianshipStatus Status { get; set; }

    public DateTimeOffset Since { get; set; }

    public DateTimeOffset? Until { get; set; }

    public Guid? AddedBy { get; set; }

    public string? EndedReason { get; set; }
}

internal enum EmailTokenPurpose
{
    ConfirmEmail,
    ResetPassword,
    ChangeEmail,

    /// <summary>"It was not me" link of the alert e-mails (24 h): revokes every session of the account.</summary>
    CloseSessions,

    /// <summary>Link of the "account deactivated" e-mail (7 days): reactivates an account deactivated for inactivity.</summary>
    ReactivateAccount,

    /// <summary>Invitation to become a guardian of <c>AccountId</c> (the ward), sent to <c>NewEmail</c> (7 days).</summary>
    GuardianInvite,

    /// <summary>Invitation to the ward <c>AccountId</c> to create its own sign-in with <c>NewEmail</c> and a password (7 days).</summary>
    WardAccess,
}

/// <summary>A one-time 2FA recovery code (<c>identity.recovery_codes</c>). Only the SHA-256 of the normalised code is stored.</summary>
internal sealed class RecoveryCode
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string CodeHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>One-time e-mail token (D-008). Only the SHA-256 hash is stored.</summary>
internal sealed class EmailToken
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public EmailTokenPurpose Purpose { get; set; }

    /// <summary>Lower-case hex SHA-256 of the token sent by mail.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>Target address for <see cref="EmailTokenPurpose.ChangeEmail"/>.</summary>
    public string? NewEmail { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>Devices an account has signed in from, to send "new device" mails.</summary>
internal sealed class KnownDevice
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>Opaque device identifier (random value kept in a long-lived cookie, stored hashed).</summary>
    public string DeviceId { get; set; } = string.Empty;

    public string? UserAgent { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }
}

/// <summary>
/// A web role on a member account (<c>identity.account_roles</c>). It only drives the "Panel" button of the public site; the admin panel
/// itself always requires the admin sign-in. <c>Source</c> is <c>manual</c> (set in the panel) or <c>admin_login</c> (copied at admin sign-in).
/// </summary>
internal sealed class AccountRole
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string Role { get; set; } = string.Empty;

    public DateTimeOffset GrantedAt { get; set; }

    /// <summary>Admin e-mail that granted the role (personal data in an internal table; never logged).</summary>
    public string? GrantedByEmail { get; set; }

    public string Source { get; set; } = AccountRoleSources.Manual;
}

internal static class AccountRoleSources
{
    public const string Manual = "manual";
    public const string AdminLogin = "admin_login";
}

/// <summary>
/// A WCA ID already on another account ("WCA ID ya vinculado", board mail): shown in the panel home until a board member
/// marks it reviewed. Account ids and the public WCA ID only; deleted with either account's erasure.
/// </summary>
internal sealed class WcaConflict
{
    public Guid Id { get; set; }

    /// <summary><c>signup</c>, <c>link</c>, ... (the <c>kind</c> of the board mail).</summary>
    public string Kind { get; set; } = string.Empty;

    public string? WcaId { get; set; }

    public Guid OwnerAccountId { get; set; }

    public Guid? AttemptedAccountId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReviewedAt { get; set; }

    public string? ReviewedByEmail { get; set; }
}

/// <summary>"No es la misma persona" in the panel home: this pair is no longer listed as a possible duplicate.</summary>
internal sealed class DuplicateDismissal
{
    /// <summary>The smaller of the two account ids (the pair is stored once).</summary>
    public Guid AccountA { get; set; }

    public Guid AccountB { get; set; }

    public DateTimeOffset DismissedAt { get; set; }

    public string? DismissedByEmail { get; set; }
}
