namespace Ams.SharedKernel.Security;

/// <summary>Names shared by every module that exposes <c>/api/admin</c> endpoints (admin cookie scheme, roles, policies).</summary>
public static class AdminAuth
{
    public const string Scheme = "admin";
    public const string CookieName = "__Host-ams-admin";

    public const string RoleBoard = "board";
    public const string RoleContentEditor = "content_editor";

    /// <summary>Requires the <c>admin</c> scheme and the <c>board</c> role.</summary>
    public const string PolicyBoard = "board";

    /// <summary>Requires the <c>admin</c> scheme and the <c>content_editor</c> or <c>board</c> role.</summary>
    public const string PolicyContentEditor = "content_editor";

    /// <summary>
    /// Sensitive actions (reveal, export): <see cref="PolicyBoard"/> plus an authentication no older than
    /// <c>AdminAuth:RecentAuthMinutes</c> (default 15). Too old: 403 ProblemDetails with <see cref="ReauthRequiredCode"/>.
    /// </summary>
    public const string PolicyRecentAuth = "recent_auth";

    /// <summary>ProblemDetails <c>code</c> of the 403 answered when the admin must re-authenticate (see <c>POST /api/admin/reauth</c>).</summary>
    public const string ReauthRequiredCode = "reauth_required";

    /// <summary>Claims of the admin principal.</summary>
    public const string ClaimEmail = "admin_email";
    public const string ClaimName = "admin_name";
    public const string ClaimAccountId = "account_id";
}
