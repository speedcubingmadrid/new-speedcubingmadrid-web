using Ams.Identity.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Membership.PublicList;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Privacy;

/// <summary>Why an account is being erased (audit <c>source</c>).</summary>
internal static class ErasureSources
{
    public const string Admin = "admin";
    public const string RetentionExMember = "retention_ex_member";
    public const string RetentionInactive = "retention_inactive";
}

/// <summary>What an erasure changed (counts only).</summary>
internal sealed record ErasureReport(IdentityErasureOutcome Identity, int PaymentsDetached, int MailRowsBlanked, bool MemberRowDeleted, int StripeEventsBlanked, int BouncesDeleted);

/// <summary>
/// Right to erasure (art. 17 GDPR) across modules. Order matters: every Membership/Messaging step is idempotent and Identity runs
/// last, so a failure half-way is repaired by running it again (the account is only "erased" once Identity says so).
/// What is kept on purpose (D-055): the account row with no personal field, membership periods and subscriptions (no personal
/// data), <b>payments</b> with their amounts, dates, receipt numbers and Stripe ids but without payer name, payer NIF and receipt
/// link (fiscal retention), consent rows without the IP hash (proof that the processing was lawful), and the audit log (append-only).
/// </summary>
internal sealed partial class AccountErasureService(
    MembershipDbContext db,
    IIdentityPrivacyApi identity,
    IMessagingApi messaging,
    IAuditLog audit,
    PublicMembersCache publicList,
    TimeProvider time,
    ILogger<AccountErasureService> logger)
{
    public async Task<ErasureReport> EraseAsync(Guid accountId, string source, string? reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var memberKeys = await db.Members.AsNoTracking().Where(m => m.AccountId == accountId).Select(m => new { m.StripeCustomerId, m.GuardianEmail }).FirstOrDefaultAsync(ct);
        var customerId = memberKeys?.StripeCustomerId;

        // Bounce records are keyed by address only: collect every address of the person before any of them is removed.
        var identityData = await identity.ExportAsync(accountId, ct);
        string?[] addresses = [identityData?.Login?.LoginEmail, identityData?.Account.ContactEmail, memberKeys?.GuardianEmail];
        var bounces = await messaging.ForgetBouncesAsync(accountId, [.. addresses.OfType<string>()], ct);

        var payments = await db.Payments
            .Where(p => (p.AccountId == accountId || p.PaidByAccountId == accountId) && (p.PayerName != null || p.PayerNif != null || p.ReceiptUrl != null))
            .ExecuteUpdateAsync(set => set
                .SetProperty(p => p.PayerName, (string?)null)
                .SetProperty(p => p.PayerNif, (string?)null)
                .SetProperty(p => p.ReceiptUrl, (string?)null)
                .SetProperty(p => p.UpdatedAt, now), ct);

        await db.Consents
            .Where(c => (c.AccountId == accountId || c.GivenByAccountId == accountId) && c.IpHash != null)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.IpHash, (string?)null), ct);
        await db.Periods
            .Where(p => p.AccountId == accountId && p.EndReason != null)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.EndReason, (string?)null), ct);
        await db.DeletionRequests
            .Where(r => r.AccountId == accountId && r.Reason != null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Reason, (string?)null), ct);

        // Raw webhook bodies hold payer names and e-mails. They are only archived (processing re-reads Stripe by id), so blank the ones of this person.
        var account = accountId.ToString();
        var customer = customerId ?? string.Empty;
#pragma warning disable EF1002 // parameterised through FormattableString
        var events = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE membership.stripe_events SET payload = jsonb_build_object()
            WHERE payload <> jsonb_build_object()
              AND (position({account} in payload::text) > 0 OR ({customer} <> '' AND position({customer} in payload::text) > 0))
            """,
            ct);
#pragma warning restore EF1002

        var memberRow = await db.Members.Where(m => m.AccountId == accountId).ExecuteDeleteAsync(ct) > 0;
        var mails = await messaging.ScrubAccountAsync(accountId, ct);
        var outcome = await identity.EraseAsync(accountId, ct);
        publicList.Invalidate();
        if (outcome is IdentityErasureOutcome.Erased or IdentityErasureOutcome.AlreadyErased
            && !await db.RetentionNotices.AnyAsync(n => n.AccountId == accountId && n.Kind == RetentionKinds.Erased, ct))
        {
            // The retention jobs look at Membership data only: this marker keeps erased accounts out of their candidate lists.
            db.RetentionNotices.Add(new RetentionNotice { Id = Guid.CreateVersion7(), AccountId = accountId, Kind = RetentionKinds.Erased, NotifiedAt = now });
            await db.SaveChangesAsync(ct);
        }

        var report = new ErasureReport(outcome, payments, mails, memberRow, events, bounces);
        if (outcome == IdentityErasureOutcome.Erased)
        {
            await audit.RecordAsync(
                "account.erased",
                "account",
                account,
                new { source, reason, paymentsDetached = payments, mailRowsBlanked = mails, memberRowDeleted = memberRow, stripeEventsBlanked = events, bouncesDeleted = bounces },
                ct);
            LogErased(source, payments, mails);
        }

        return report;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account erased (source {Source}): {Payments} payment(s) detached, {Mails} e-mail log row(s) blanked")]
    private partial void LogErased(string source, int payments, int mails);
}
