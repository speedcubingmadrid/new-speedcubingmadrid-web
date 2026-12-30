using System.Globalization;
using System.Security.Claims;
using System.Text;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Admin;

/// <summary>A person in the panel home lists. Names only: the birth date is never sent (personal data, never log it).</summary>
internal sealed record PendingPerson(Guid AccountId, string FirstName, string LastName, string Username);

/// <summary>An unreviewed "WCA ID ya vinculado". <c>Attempted</c> is null for a WCA sign-up (no account yet).</summary>
internal sealed record WcaConflictItem(Guid Id, string Kind, string? WcaId, DateTimeOffset CreatedAt, PendingPerson? Owner, PendingPerson? Attempted);

/// <summary>Accounts with the same name, surnames and birth date (folded: case, accents and spaces ignored), and their age.</summary>
internal sealed record DuplicateGroup(int? Age, IReadOnlyList<PendingPerson> People);

/// <summary>A tutored account aged 18 or more that has no own sign-in yet: only its guardians can enter it.</summary>
internal sealed record AdultWardItem(PendingPerson Person, int Age, IReadOnlyList<PendingPerson> Guardians);

/// <summary><c>GET /api/admin/pendings</c>: what the board should look at, shown on the panel home.</summary>
internal sealed record AdminPendingsResponse(
    IReadOnlyList<WcaConflictItem> WcaConflicts,
    IReadOnlyList<DuplicateGroup> PossibleDuplicates,
    IReadOnlyList<AdultWardItem> AdultWardsWithoutAccess);

internal sealed record DismissDuplicateBody(IReadOnlyList<Guid>? AccountIds = null);

internal static class PendingAuditActions
{
    public const string WcaConflictReviewed = "identity.wca_conflict_reviewed";
    public const string DuplicateDismissed = "identity.duplicate_dismissed";
}

/// <summary>
/// Panel home pendings of the Identity module (the Membership dashboard adds the open deletion requests). Birth dates are
/// encrypted (Q-002), so duplicates and ages are worked out in memory; the account table is small (a few thousand rows).
/// </summary>
internal sealed class AdminPendingsService(IdentityDbContext db, IAuditLog audit, TimeProvider time)
{
    /// <summary>Most items per list (the board resolves them a few at a time).</summary>
    internal const int MaxItems = 50;

    public async Task<AdminPendingsResponse> GetAsync(CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.DeletedAt == null)
            .Select(a => new { a.Id, a.FirstName, a.LastName, a.Username, a.BirthDate, a.CreatedAt })
            .ToListAsync(ct);
        var people = accounts.ToDictionary(a => a.Id, a => new PendingPerson(a.Id, a.FirstName, a.LastName, a.Username));
        var today = MadridClock.Today(time);
        int? AgeOf(DateOnly? birth) => birth is { } b && b <= today ? AgeCalculator.AgeOn(b, today) : null;

        var conflicts = (await db.WcaConflicts.AsNoTracking()
                .Where(c => c.ReviewedAt == null)
                .OrderByDescending(c => c.CreatedAt)
                .Take(MaxItems)
                .ToListAsync(ct))
            .Select(c => new WcaConflictItem(
                c.Id,
                c.Kind,
                c.WcaId,
                c.CreatedAt,
                people.GetValueOrDefault(c.OwnerAccountId),
                c.AttemptedAccountId is { } a ? people.GetValueOrDefault(a) : null))
            .ToList();

        var dismissed = (await db.DuplicateDismissals.AsNoTracking().Select(d => new { d.AccountA, d.AccountB }).ToListAsync(ct))
            .Select(d => (d.AccountA, d.AccountB))
            .ToHashSet();
        var duplicates = accounts
            .Where(a => a.BirthDate is not null)
            .GroupBy(a => (Fold(a.FirstName), Fold(a.LastName), a.BirthDate))
            .Where(g => g.Count() > 1)
            .Select(g => g.OrderBy(a => a.Id).ToList())
            .Where(g => PairsOf(g.Select(a => a.Id).ToList()).Any(p => !dismissed.Contains(p)))
            .OrderByDescending(g => g.Max(a => a.CreatedAt)) // newest first
            .Select(g => new DuplicateGroup(AgeOf(g[0].BirthDate), [.. g.Select(a => people[a.Id])]))
            .Take(MaxItems)
            .ToList();

        var withCredential = (await db.Credentials.AsNoTracking().Select(c => c.AccountId).ToListAsync(ct)).ToHashSet();
        var active = await db.Guardianships.AsNoTracking()
            .Where(g => g.Status == GuardianshipStatus.Active)
            .Select(g => new { g.WardAccountId, g.GuardianAccountId })
            .ToListAsync(ct);
        var byId = accounts.ToDictionary(a => a.Id);
        var adultWards = active
            .GroupBy(g => g.WardAccountId)
            .Where(g => !withCredential.Contains(g.Key) && people.ContainsKey(g.Key))
            .Select(g => (Ward: g.Key, Age: AgeOf(byId[g.Key].BirthDate), Guardians: g.Select(x => x.GuardianAccountId).ToList()))
            .Where(x => x.Age >= AgeCalculator.AdultAge)
            .OrderByDescending(x => byId[x.Ward].CreatedAt) // newest first
            .Take(MaxItems)
            .Select(x => new AdultWardItem(
                people[x.Ward],
                x.Age!.Value,
                [.. x.Guardians.Where(people.ContainsKey).Select(id => people[id])]))
            .ToList();

        return new AdminPendingsResponse(conflicts, duplicates, adultWards);
    }

    /// <summary>"Revisado": the conflict leaves the home list (it stays in the audit log).</summary>
    public async Task<bool> ReviewConflictAsync(Guid id, ClaimsPrincipal admin, CancellationToken ct)
    {
        var conflict = await db.WcaConflicts.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (conflict is null)
        {
            return false;
        }

        if (conflict.ReviewedAt is null)
        {
            conflict.ReviewedAt = time.GetUtcNow();
            conflict.ReviewedByEmail = admin.FindFirstValue(AdminAuth.ClaimEmail);
            await db.SaveChangesAsync(ct);
            await audit.RecordAsync(PendingAuditActions.WcaConflictReviewed, "account", conflict.OwnerAccountId.ToString(), new { conflict = id }, ct);
        }

        return true;
    }

    /// <summary>"No es la misma persona": every pair of these accounts stops being listed as a possible duplicate.</summary>
    public async Task<bool> DismissDuplicateAsync(IReadOnlyList<Guid> accountIds, ClaimsPrincipal admin, CancellationToken ct)
    {
        var ids = accountIds.Distinct().Order().ToList();
        if (ids.Count < 2 || await db.Accounts.CountAsync(a => ids.Contains(a.Id) && a.DeletedAt == null, ct) != ids.Count)
        {
            return false;
        }

        var existing = (await db.DuplicateDismissals.AsNoTracking()
                .Where(d => ids.Contains(d.AccountA) && ids.Contains(d.AccountB))
                .Select(d => new { d.AccountA, d.AccountB })
                .ToListAsync(ct))
            .Select(d => (d.AccountA, d.AccountB))
            .ToHashSet();
        var now = time.GetUtcNow();
        var email = admin.FindFirstValue(AdminAuth.ClaimEmail);
        foreach (var (a, b) in PairsOf(ids).Where(p => !existing.Contains(p)))
        {
            db.DuplicateDismissals.Add(new DuplicateDismissal { AccountA = a, AccountB = b, DismissedAt = now, DismissedByEmail = email });
        }

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(PendingAuditActions.DuplicateDismissed, "account", ids[0].ToString(), new { accounts = ids }, ct);
        return true;
    }

    /// <summary>Every pair (smaller id first) of ids sorted ascending.</summary>
    internal static IEnumerable<(Guid, Guid)> PairsOf(IReadOnlyList<Guid> sorted)
    {
        for (var i = 0; i < sorted.Count; i++)
        {
            for (var j = i + 1; j < sorted.Count; j++)
            {
                yield return (sorted[i], sorted[j]);
            }
        }
    }

    /// <summary>Lower case, no diacritics, single spaces: "José  María" and "jose maria" match.</summary>
    internal static string Fold(string text)
    {
        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var space = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space && builder.Length > 0)
            {
                builder.Append(' ');
            }

            space = false;
            builder.Append(c);
        }

        return builder.ToString();
    }
}
