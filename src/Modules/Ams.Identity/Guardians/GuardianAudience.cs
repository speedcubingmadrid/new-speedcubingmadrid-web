using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Guardians;

/// <summary>One addressee of an account notice: an e-mail, the first name to greet and the account it belongs to.</summary>
internal sealed record NoticeRecipient(string Email, string FirstName, Guid AccountId);

/// <summary>
/// Who receives the notices of an account (spec "Los avisos de la cuenta de un menor llegan a todos sus tutores y, si tiene
/// 14 años o más y acceso propio, también a él"): an adult (or an account nobody tutors) gets them itself; a minor's go to
/// every active guardian with its own sign-in, plus the minor from 14 on when it has its own access.
/// </summary>
internal static class GuardianAudience
{
    public const int OwnCopyAge = 14;

    /// <summary>Login e-mails of the active guardians of <paramref name="accountId"/> that can sign in themselves.</summary>
    public static async Task<IReadOnlyList<string>> GuardianEmailsAsync(IdentityDbContext db, Guid accountId, CancellationToken ct) =>
        [.. (await GuardiansAsync(db, accountId, ct)).Select(g => g.Email)];

    public static async Task<IReadOnlyList<NoticeRecipient>> GuardiansAsync(IdentityDbContext db, Guid accountId, CancellationToken ct) =>
        await (
            from g in db.Guardianships.AsNoTracking()
            where g.WardAccountId == accountId && g.Status == GuardianshipStatus.Active
            join a in db.Accounts.AsNoTracking() on g.GuardianAccountId equals a.Id
            where a.DeletedAt == null
            join c in db.Credentials.AsNoTracking() on a.Id equals c.AccountId
            orderby g.Since
            select new NoticeRecipient(c.UserName!, a.FirstName, a.Id))
            .ToListAsync(ct);

    /// <summary>The addressees of a notice about <paramref name="accountId"/> (empty when nobody can be written to).</summary>
    public static async Task<IReadOnlyList<NoticeRecipient>> ForAccountAsync(IdentityDbContext db, Guid accountId, TimeProvider time, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking()
            .Where(a => a.Id == accountId && a.DeletedAt == null)
            .Select(a => new { a.FirstName, a.BirthDate })
            .FirstOrDefaultAsync(ct);
        if (account is null)
        {
            return [];
        }

        var own = await db.Credentials.AsNoTracking().Where(c => c.AccountId == accountId).Select(c => c.UserName).FirstOrDefaultAsync(ct);
        var age = account.BirthDate is { } birth ? AgeRules.Describe(birth, time) : null;
        var guardians = age is { IsMinor: true } ? await GuardiansAsync(db, accountId, ct) : [];
        var result = new List<NoticeRecipient>(guardians);
        var ownCopy = guardians.Count == 0 || age is { Age: >= OwnCopyAge };
        if (own is not null && ownCopy && !result.Any(r => string.Equals(r.Email, own, StringComparison.OrdinalIgnoreCase)))
        {
            result.Add(new NoticeRecipient(own, account.FirstName, accountId));
        }

        return result;
    }
}
