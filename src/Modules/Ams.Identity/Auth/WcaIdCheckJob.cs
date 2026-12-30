using Ams.Identity.Contracts;
using Ams.Identity.Guardians;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Outbox;
using Ams.Wca;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Identity.Auth;

/// <summary>
/// Nightly <see cref="IdentityJobs.WcaIdCheckJobId"/>: linked WCA accounts without WCA ID get it once the WCA assigns one.
/// One WCA request per account, sequential, at most <see cref="BatchSize"/> per night (the oldest links first). A WCA ID that is
/// already on another account is not saved: the board is mailed (again every night until it is fixed in the panel).
/// A WCA failure stops the run (tomorrow it tries again); nothing is half-saved because each account is saved on its own.
/// </summary>
internal sealed partial class WcaIdCheckJob(
    IdentityDbContext db,
    IWcaClient wca,
    WcaAccountService accounts,
    IdentityMailer mailer,
    AuthLinks links,
    IAuditLog audit,
    TimeProvider time,
    ILogger<WcaIdCheckJob> logger)
{
    public const int BatchSize = 500;

    public async Task CheckWcaIdsAsync(CancellationToken cancellationToken)
    {
        var pending = await db.Accounts.AsNoTracking()
            .Where(a => a.WcaUserId != null && a.WcaId == null && a.DeletedAt == null)
            .OrderBy(a => a.CreatedAt)
            .Select(a => new { a.Id, WcaUserId = a.WcaUserId!.Value })
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        var assigned = 0;
        foreach (var item in pending)
        {
            var wcaId = WcaIds.Normalize(await wca.GetUserWcaIdAsync(item.WcaUserId, cancellationToken));
            if (wcaId is null)
            {
                continue;
            }

            if (await db.Accounts.AnyAsync(a => a.WcaId == wcaId && a.Id != item.Id, cancellationToken))
            {
                await accounts.ReportConflictAsync("nightly", new WcaPerson(item.WcaUserId, wcaId, string.Empty, null), item.Id, await OwnerAsync(wcaId, item.Id, cancellationToken), cancellationToken);
                continue;
            }

            var account = await db.Accounts.FirstAsync(a => a.Id == item.Id, cancellationToken);
            account.WcaId = wcaId;
            db.Set<OutboxMessage>().Add(OutboxMessage.From(new WcaLinked(time.GetUtcNow(), account.Id, wcaId)));
            await db.SaveChangesAsync(cancellationToken);
            assigned++;

            await audit.RecordAsync(IdentityAuditActions.WcaIdAssigned, "account", account.Id.ToString(), new { source = "nightly" }, cancellationToken);
            // A minor's notice goes to its guardians (and to the minor from 14 on with own access).
            foreach (var to in await GuardianAudience.ForAccountAsync(db, account.Id, time, cancellationToken))
            {
                var ward = to.AccountId == account.Id ? null : account.FirstName;
                mailer.Enqueue(IdentityEmails.WcaIdAssigned(to.Email, to.FirstName, wcaId, links.Account, to.AccountId, ward));
            }
        }

        LogDone(logger, pending.Count, assigned);
    }

    private async Task<Guid> OwnerAsync(string wcaId, Guid except, CancellationToken ct) =>
        await db.Accounts.AsNoTracking().Where(a => a.WcaId == wcaId && a.Id != except).Select(a => a.Id).FirstAsync(ct);

    [LoggerMessage(Level = LogLevel.Information, Message = "WCA ID check: {Checked} linked account(s) without WCA ID checked, {Assigned} got one")]
    private static partial void LogDone(ILogger logger, int @checked, int assigned);
}
