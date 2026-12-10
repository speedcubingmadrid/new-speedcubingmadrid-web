using System.Security.Claims;
using Ams.Identity.Auth;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Admin;

internal sealed record UpdateRolesBody(string[]? Roles = null, string? Version = null);

internal sealed class UpdateRolesValidator : AbstractValidator<UpdateRolesBody>
{
    public UpdateRolesValidator()
    {
        RuleFor(x => x.Roles).NotNull().WithErrorCode("roles_required").WithMessage("roles_required");
        RuleForEach(x => x.Roles).Must(r => r is AdminAuth.RoleBoard or AdminAuth.RoleContentEditor)
            .WithErrorCode("role_invalid").WithMessage("role_invalid");
        RuleFor(x => x.Version).Must(v => v is null || uint.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
            .WithErrorCode("version_invalid").WithMessage("version_invalid");
    }
}

/// <summary>Reads web roles of an account (used by <c>/api/me</c>, the people file and the list).</summary>
internal static class AccountRoleStore
{
    public static async Task<IReadOnlyList<string>> RolesAsync(IdentityDbContext db, Guid accountId, CancellationToken ct) =>
        await db.AccountRoles.AsNoTracking().Where(r => r.AccountId == accountId).Select(r => r.Role).OrderBy(r => r).ToListAsync(ct);
}

/// <summary>Writes web roles: manual edits from the panel and the automatic copy at admin sign-in.</summary>
internal sealed class AccountRoleService(IdentityDbContext db, IAuditLog audit, TimeProvider time)
{
    public async Task<IResult> SetAsync(Guid accountId, UpdateRolesBody body, ClaimsPrincipal admin, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, ct);
        if (account is null)
        {
            return AdminEndpoints.NotFound();
        }

        if (body.Version is not null && uint.Parse(body.Version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture) != account.Version)
        {
            return AuthEndpoints.Problem(409, "concurrency_conflict", "La ficha ha cambiado desde que se cargó. Vuelve a abrirla.");
        }

        var wanted = body.Roles!.Distinct().Order(StringComparer.Ordinal).ToArray();
        var current = await db.AccountRoles.Where(r => r.AccountId == accountId).ToListAsync(ct);
        var linked = Guid.TryParse(admin.FindFirstValue(AdminAuth.ClaimAccountId), out var adminAccount) && adminAccount == accountId;
        if (linked && current.Any(r => r.Role == AdminAuth.RoleBoard) && !wanted.Contains(AdminAuth.RoleBoard))
        {
            return AuthEndpoints.Problem(409, "cannot_remove_own_board_role", "No puedes quitarte a ti mismo el rol de Junta directiva.");
        }

        var adminEmail = admin.FindFirstValue(AdminAuth.ClaimEmail);
        var removed = current.Where(r => !wanted.Contains(r.Role)).ToList();
        var added = wanted.Where(r => current.All(c => c.Role != r)).ToList();
        if (removed.Count > 0 || added.Count > 0)
        {
            db.AccountRoles.RemoveRange(removed);
            foreach (var role in added)
            {
                db.AccountRoles.Add(NewRole(accountId, role, adminEmail, AccountRoleSources.Manual));
            }

            await db.SaveChangesAsync(ct);
            await audit.RecordAsync("identity.person.roles_changed", "account", accountId.ToString(), new { added, removed = removed.Select(r => r.Role).ToArray(), roles = wanted }, ct);
        }

        return TypedResults.Ok(new UpdateRolesResponse(wanted));
    }

    /// <summary>
    /// Admin sign-in seam: copies the roles of the admin session to the member account (same login e-mail), source <c>admin_login</c>.
    /// The dev login only adds. With Google (<paramref name="authoritative"/>) the Workspace groups are the source of truth: roles
    /// with source <c>admin_login</c> that the groups no longer give are removed. Roles set by hand in the panel are never touched.
    /// </summary>
    public async Task GrantFromAdminLoginAsync(Guid accountId, string adminEmail, IReadOnlyCollection<string> roles, CancellationToken ct, bool authoritative = false)
    {
        var wanted = roles.Where(r => r is AdminAuth.RoleBoard or AdminAuth.RoleContentEditor).Distinct().ToList();
        var existing = await db.AccountRoles.Where(r => r.AccountId == accountId).ToListAsync(ct);
        var added = wanted.Where(r => existing.All(e => e.Role != r)).ToList();
        var removed = authoritative
            ? existing.Where(e => e.Source == AccountRoleSources.AdminLogin && !wanted.Contains(e.Role)).ToList()
            : [];
        if (added.Count == 0 && removed.Count == 0)
        {
            return;
        }

        db.AccountRoles.RemoveRange(removed);
        foreach (var role in added)
        {
            db.AccountRoles.Add(NewRole(accountId, role, adminEmail, AccountRoleSources.AdminLogin));
        }

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(
            "identity.person.roles_changed",
            "account",
            accountId.ToString(),
            new { added, removed = removed.Select(r => r.Role).ToArray(), source = AccountRoleSources.AdminLogin },
            ct);
    }

    private AccountRole NewRole(Guid accountId, string role, string? by, string source) => new()
    {
        Id = Guid.CreateVersion7(),
        AccountId = accountId,
        Role = role,
        GrantedAt = time.GetUtcNow(),
        GrantedByEmail = by,
        Source = source,
    };
}
