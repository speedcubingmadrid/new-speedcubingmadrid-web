using System.Globalization;
using System.Security.Claims;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Admin;

/// <summary>How an admin session was opened (ticket item <c>method</c>).</summary>
internal static class AdminLoginMethods
{
    public const string Dev = "dev";
    public const string Google = "google";
}

/// <param name="Method">One of <see cref="AdminLoginMethods"/>.</param>
/// <param name="AbsoluteExpiry">
/// Keeps the 8 h cap of an existing session (Google re-authentication opens a new ticket because the <c>SameSite=Strict</c>
/// cookie is not sent on the callback). Null or past = a fresh 8 h window.
/// </param>
/// <param name="Reauthentication">Audit only: the sign-in confirmed an existing session.</param>
internal sealed record AdminSignInOptions(string Method, DateTimeOffset? AbsoluteExpiry = null, bool Reauthentication = false)
{
    public static readonly AdminSignInOptions Dev = new(AdminLoginMethods.Dev);
}

internal sealed class AdminSignIn(IdentityDbContext db, AccountRoleService accountRoles, IAuditLog audit, TimeProvider time) : IAdminSignIn
{
    public async Task SignInAsync(HttpContext http, string email, string name, IReadOnlyCollection<string> roles, AdminSignInOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        var normalized = email.Trim().ToLowerInvariant();
        var google = options.Method == AdminLoginMethods.Google;

        // Link to the member account with the same login e-mail, if any (for audit and "my own record" checks).
        var accountId = await db.Credentials.AsNoTracking()
            .Where(c => c.UserName == normalized)
            .Select(c => (Guid?)c.AccountId)
            .FirstOrDefaultAsync(cancellationToken);

        // "First login": the account never had a role copied from an admin sign-in (unlinked admins count as first logins).
        var firstLogin = accountId is not { } known || !await db.AccountRoles.AsNoTracking().AnyAsync(r => r.AccountId == known && r.Source == AccountRoleSources.AdminLogin, cancellationToken);

        if (accountId is { } linkedId)
        {
            // Web roles follow the admin sign-in. With Google the groups are the source of truth (also removes); dev only adds.
            await accountRoles.GrantFromAdminLoginAsync(linkedId, normalized, roles, cancellationToken, authoritative: google);
        }

        var claims = new List<Claim>
        {
            new(AdminAuth.ClaimEmail, normalized),
            new(AdminAuth.ClaimName, name),
        };
        claims.AddRange(roles.Distinct().Select(r => new Claim(ClaimTypes.Role, r)));
        if (accountId is { } id)
        {
            claims.Add(new Claim(AdminAuth.ClaimAccountId, id.ToString()));
        }

        var identity = new ClaimsIdentity(claims, AdminAuth.Scheme, AdminAuth.ClaimName, ClaimTypes.Role);
        var properties = new AuthenticationProperties { IsPersistent = false };
        var now = time.GetUtcNow();
        var fresh = now + AdminSessionRules.Absolute;
        var absolute = options.AbsoluteExpiry is { } kept && kept > now && kept < fresh ? kept : fresh;
        properties.Items[AdminSessionRules.AbsoluteExpiryItem] = absolute.ToString("O", CultureInfo.InvariantCulture);
        properties.Items[AdminSessionRules.AuthTimeItem] = now.ToString("O", CultureInfo.InvariantCulture);
        properties.Items[AdminSessionRules.MethodItem] = options.Method;
        if (google)
        {
            properties.Items[AdminSessionRules.GroupsCheckedItem] = now.ToString("O", CultureInfo.InvariantCulture);
        }

        var principal = new ClaimsPrincipal(identity);
        await http.SignInAsync(AdminAuth.Scheme, principal, properties);
        http.User = principal; // so the audit row carries the admin as actor (the host reads it from HttpContext.User)
        await audit.RecordAsync(SecurityAuditActions.AdminLogin, "admin", null, new { firstLogin, method = options.Method, reauth = options.Reauthentication }, cancellationToken);
    }

    public async Task RefreshAuthTimeAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        var current = await http.AuthenticateAsync(AdminAuth.Scheme);
        if (!current.Succeeded || current.Properties is null)
        {
            return;
        }

        // Same principal (claims unchanged, so the CSRF token stays valid) and same absolute expiry; only auth_time moves.
        var properties = new AuthenticationProperties(new Dictionary<string, string?>(current.Properties.Items)) { IsPersistent = false };
        properties.Items[AdminSessionRules.AuthTimeItem] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
        await http.SignInAsync(AdminAuth.Scheme, current.Principal, properties);
    }
}
