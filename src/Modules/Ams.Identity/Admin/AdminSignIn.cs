using System.Globalization;
using System.Security.Claims;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Admin;

internal sealed class AdminSignIn(IdentityDbContext db, AccountRoleService accountRoles, IAuditLog audit, TimeProvider time) : IAdminSignIn
{
    public async Task SignInAsync(HttpContext http, string email, string name, IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        var normalized = email.Trim().ToLowerInvariant();

        // Link to the member account with the same login e-mail, if any (for audit and "my own record" checks).
        var accountId = await db.Credentials.AsNoTracking()
            .Where(c => c.UserName == normalized)
            .Select(c => (Guid?)c.AccountId)
            .FirstOrDefaultAsync(cancellationToken);

        // "First login": the account never had a role copied from an admin sign-in (unlinked admins count as first logins).
        var firstLogin = accountId is not { } known || !await db.AccountRoles.AsNoTracking().AnyAsync(r => r.AccountId == known && r.Source == AccountRoleSources.AdminLogin, cancellationToken);

        if (accountId is { } linkedId)
        {
            // Web roles follow the admin sign-in (additive; removal is manual in the panel). TODO(M2.9): with Google the group check is the source of truth.
            await accountRoles.GrantFromAdminLoginAsync(linkedId, normalized, roles, cancellationToken);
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
        properties.Items[AdminSessionRules.AbsoluteExpiryItem] = (now + AdminSessionRules.Absolute).ToString("O", CultureInfo.InvariantCulture);
        properties.Items[AdminSessionRules.AuthTimeItem] = now.ToString("O", CultureInfo.InvariantCulture);
        var principal = new ClaimsPrincipal(identity);
        await http.SignInAsync(AdminAuth.Scheme, principal, properties);
        http.User = principal; // so the audit row carries the admin as actor (the host reads it from HttpContext.User)
        await audit.RecordAsync(SecurityAuditActions.AdminLogin, "admin", null, new { firstLogin }, cancellationToken);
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
