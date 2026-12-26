using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ams.Identity.Auth;
using Ams.Identity.Contracts;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Paging;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Admin;

/// <summary>Item of <c>GET /api/admin/people</c>. Personal data: never log it.</summary>
internal sealed record PersonListItem(
    Guid AccountId,
    string FirstName,
    string LastName,
    string Username,
    string Email,
    string? WcaId,
    bool EmailConfirmed,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> Roles);

/// <summary>Identity part of a person's file. The birth date is never included: only <c>isMinor</c> and <c>age</c>.</summary>
internal sealed record PersonFile(
    Guid AccountId,
    string FirstName,
    string LastName,
    string Username,
    string Email,
    string? WcaId,
    bool EmailConfirmed,
    DateTimeOffset CreatedAt,
    bool? IsMinor,
    int? Age,
    bool LockedOut,
    int SessionsActive,
    string Version,
    IReadOnlyList<string> Roles,
    int? WcaUserId = null);

internal sealed record UpdatePersonBody(string FirstName = "", string LastName = "", string? WcaId = null, string? Version = null);

internal sealed record RevealPersonBody(string[]? Fields = null, string? Reason = null);

internal sealed record RevealPersonResponse(DateOnly? BirthDate);

internal sealed partial class UpdatePersonValidator : AbstractValidator<UpdatePersonBody>
{
    [GeneratedRegex(@"^\d{4}[A-Z]{4}\d{2}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex WcaIdPattern();

    public UpdatePersonValidator()
    {
        RuleFor(x => x.FirstName).PersonName();
        RuleFor(x => x.LastName).PersonName();
        RuleFor(x => x.WcaId)
            .Must(v => string.IsNullOrWhiteSpace(v) || WcaIdPattern().IsMatch(v.Trim().ToUpperInvariant()))
            .WithErrorCode("wca_id_invalid").WithMessage("wca_id_invalid");
        RuleFor(x => x.Version).Must(v => uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .WithErrorCode("version_required").WithMessage("version_required");
    }
}

internal sealed class RevealPersonValidator : AbstractValidator<RevealPersonBody>
{
    public const string BirthDateField = "birthDate";

    public RevealPersonValidator()
    {
        RuleFor(x => x.Fields).Must(f => f is { Length: > 0 } && f.All(x => x == BirthDateField))
            .WithErrorCode("fields_invalid").WithMessage("fields_invalid");
        RuleFor(x => x.Reason).Must(r => r is not null && r.Trim().Length is >= 3 and <= 200)
            .WithErrorCode("reason_required").WithMessage("reason_required");
    }
}

/// <summary>Identity side of the admin people screens: search, file, edit and reveal of sensitive fields.</summary>
internal sealed class AdminPeopleService(
    IdentityDbContext db,
    IAuditLog audit,
    ISensitiveAccessLog sensitiveLog,
    TimeProvider time)
{
    private const int MaxTokens = 6;
    private const int MaxTokenLength = 100;

#pragma warning disable EF1002 // only constants, parameter placeholders and escaped-by-parameter tokens are interpolated
    public async Task<PagedResult<PersonListItem>> SearchAsync(string? q, PagedQuery paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paging);
        var (where, args) = BuildWhere(q);
        const string From = """
            FROM identity.accounts a
            LEFT JOIN identity.credentials c ON c.account_id = a.id
            """;

        var total = (await db.Database
            .SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" {From} WHERE a.deleted_at IS NULL{where}", args)
            .ToListAsync(ct))[0];

        var pageArgs = args.Concat([paging.SafePageSize, paging.Skip]).ToArray();
        var limit = $"LIMIT {{{args.Length}}} OFFSET {{{args.Length + 1}}}";
        var rows = await db.Database.SqlQueryRaw<PersonRow>(
            $"""
            SELECT a.id AS account_id, a.first_name AS first_name, a.last_name AS last_name, a.username AS username,
                   COALESCE(c.login_email, a.contact_email, '') AS email, a.wca_id AS wca_id,
                   COALESCE(c.email_confirmed, false) AS email_confirmed, a.created_at AS created_at
            {From}
            WHERE a.deleted_at IS NULL{where}
            ORDER BY lower(a.last_name), lower(a.first_name), a.id
            {limit}
            """,
            pageArgs).ToListAsync(ct);

        var ids = rows.Select(r => r.AccountId).ToList();
        var roleRows = await db.AccountRoles.AsNoTracking().Where(r => ids.Contains(r.AccountId)).Select(r => new { r.AccountId, r.Role }).ToListAsync(ct);
        var rolesById = roleRows.GroupBy(r => r.AccountId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(r => r.Role).Order(StringComparer.Ordinal)]);

        return PagedResult.Create<PersonListItem>(
            [.. rows.Select(r => new PersonListItem(r.AccountId, r.FirstName, r.LastName, r.Username, r.Email, r.WcaId, r.EmailConfirmed, r.CreatedAt, rolesById.GetValueOrDefault(r.AccountId) ?? []))],
            paging,
            total);
    }

#pragma warning restore EF1002

    /// <summary>One condition per search token (all must match): name (accent-insensitive), user name, WCA ID or e-mail.</summary>
    private static (string Where, object[] Args) BuildWhere(string? q)
    {
        var tokens = (q ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(MaxTokens)
            .Select(t => t.Length > MaxTokenLength ? t[..MaxTokenLength] : t)
            .ToArray();
        var sql = new StringBuilder();
        var args = new object[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            args[i] = tokens[i].Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            var p = $"('%' || identity.immutable_unaccent(lower({{{i}}})) || '%')";
            sql.Append(CultureInfo.InvariantCulture,
                $" AND (identity.immutable_unaccent(lower(a.first_name || ' ' || a.last_name)) LIKE {p} OR a.username LIKE {p} OR lower(a.wca_id) LIKE {p} OR lower(a.contact_email) LIKE {p} OR c.login_email LIKE {p})");
        }

        return (sql.ToString(), args);
    }

    public async Task<PersonFile?> GetAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, ct);
        if (account is null)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == id, ct);
        var activeSince = now - AuthConstants.RememberMe;
        var sessions = await db.Sessions.CountAsync(s => s.AccountId == id && s.RevokedAt == null && s.LastSeenAt >= activeSince, ct);
        var age = account.BirthDate is { } birth ? AgeRules.Describe(birth, time) : null;
        return new PersonFile(
            account.Id,
            account.FirstName,
            account.LastName,
            account.Username,
            credential?.UserName ?? account.ContactEmail ?? string.Empty,
            account.WcaId,
            credential?.EmailConfirmed == true,
            account.CreatedAt,
            age?.IsMinor,
            age?.Age,
            credential?.LockoutEnd is { } end && end > now,
            sessions,
            account.Version.ToString(CultureInfo.InvariantCulture),
            await AccountRoleStore.RolesAsync(db, id, ct),
            account.WcaUserId);
    }

    public async Task<IResult> UpdateAsync(Guid id, UpdatePersonBody body, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, ct);
        if (account is null)
        {
            return AdminEndpoints.NotFound();
        }

        var version = uint.Parse(body.Version!, NumberStyles.None, CultureInfo.InvariantCulture);
        if (version != account.Version)
        {
            return Conflict();
        }

        var firstName = body.FirstName.Trim();
        var lastName = body.LastName.Trim();
        var wcaId = string.IsNullOrWhiteSpace(body.WcaId) ? null : body.WcaId.Trim().ToUpperInvariant();
        if (wcaId is not null && wcaId != account.WcaId
            && await db.Accounts.AnyAsync(a => a.WcaId == wcaId && a.Id != id, ct))
        {
            return AuthEndpoints.Problem(409, "wca_id_taken", "Ese WCA ID ya está asignado a otra persona.");
        }

        var changed = new List<string>();
        if (account.FirstName != firstName)
        {
            changed.Add("firstName");
        }

        if (account.LastName != lastName)
        {
            changed.Add("lastName");
        }

        if (account.WcaId != wcaId)
        {
            changed.Add("wcaId");
        }

        if (changed.Count > 0)
        {
            account.FirstName = firstName;
            account.LastName = lastName;
            account.WcaId = wcaId;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict();
            }

            await audit.RecordAsync("identity.person.updated", "account", id.ToString(), new { fields = changed }, ct);
        }

        return TypedResults.Ok(await GetAsync(id, ct));
    }

    public async Task<IResult> RevealAsync(Guid id, RevealPersonBody body, CancellationToken ct)
    {
        var exists = await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == id && a.DeletedAt == null, ct);
        if (!exists)
        {
            return AdminEndpoints.NotFound();
        }

        var birthDate = await db.Accounts.AsNoTracking().Where(a => a.Id == id).Select(a => a.BirthDate).FirstOrDefaultAsync(ct);
        // The access is logged before the value leaves the service; the reason is the only thing stored.
        await sensitiveLog.ViewedAsync("account", id.ToString(), body.Reason!.Trim(), ct);
        return TypedResults.Ok(new RevealPersonResponse(birthDate));
    }

    private static IResult Conflict() =>
        AuthEndpoints.Problem(409, "concurrency_conflict", "La ficha ha cambiado desde que se cargó. Vuelve a abrirla.");

    /// <summary>Column names follow the snake_case naming convention of the context (aliases in the query).</summary>
    private sealed class PersonRow
    {
        public Guid AccountId { get; set; }

        public string FirstName { get; set; } = string.Empty;

        public string LastName { get; set; } = string.Empty;

        public string Username { get; set; } = string.Empty;

        public string Email { get; set; } = string.Empty;

        public string? WcaId { get; set; }

        public bool EmailConfirmed { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }
}
