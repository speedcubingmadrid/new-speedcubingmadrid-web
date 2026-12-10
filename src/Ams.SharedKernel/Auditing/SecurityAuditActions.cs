namespace Ams.SharedKernel.Auditing;

/// <summary>
/// Stable audit action names that the security alert job of the Audit module reacts to (<c>docs/technical/security.md</c>).
/// Modules write them with <see cref="IAuditLog"/>; the <c>data</c> object must never carry sensitive values, IPs or free text.
/// </summary>
public static class SecurityAuditActions
{
    /// <summary>A failed sign-in (wrong password or unknown account; never record which). Entity <c>account</c>, no id for unknown accounts.</summary>
    public const string LoginFailed = "auth.login_failed";

    /// <summary>An account was locked out after repeated failures. Entity <c>account</c>.</summary>
    public const string LockedOut = "auth.locked_out";

    /// <summary>
    /// An admin signed in to the panel. Actor e-mail filled by the host; data <c>{ firstLogin: bool, method: "dev"|"google", reauth: bool }</c>.
    /// </summary>
    public const string AdminLogin = "admin.login";

    /// <summary>A Google sign-in to the panel was refused (wrong domain, not in the groups). Entity <c>admin</c>; data <c>{ reason }</c>, no e-mail.</summary>
    public const string AdminLoginRejected = "admin.login_rejected";

    /// <summary>A Google admin session ended because the hourly group check no longer gives the same roles. Actor = the admin; data <c>{ reason }</c>.</summary>
    public const string AdminAccessRevoked = "admin.access_revoked";

    /// <summary>Roles of an account changed (already written by Identity).</summary>
    public const string RolesChanged = "identity.person.roles_changed";

    /// <summary>Someone looked at sensitive data (already written by <see cref="ISensitiveAccessLog"/>).</summary>
    public const string SensitiveView = "sensitive.view";

    /// <summary>A member export (already written by Membership); data carries <c>includeSensitive</c> and <c>rows</c>.</summary>
    public const string MembersExported = "members.exported";

    /// <summary>An inbound webhook was rejected (bad signature, unreadable payload). Entity <c>webhook</c>, id = provider name.</summary>
    public const string WebhookRejected = "webhook.rejected";
}
