using Ams.Identity.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Membership.PublicList;
using Ams.Membership.Contracts;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Outbox;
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
internal sealed record ErasureReport(
    IdentityErasureOutcome Identity,
    int PaymentsDeleted,
    int MailRowsDeleted,
    bool MemberRowDeleted,
    int StripeEventsBlanked,
    int BouncesDeleted,
    Guid? LegalRecordId);

/// <summary>
/// Right to erasure (art. 17 GDPR) across modules, as decided by the board on 2026-12-12: <b>everything</b> of the account
/// is deleted except the audit log. What the law requires to keep (membership book: name, NIF, periods; payments with the
/// payer identity; consent proofs) is first copied into an <b>encrypted</b> legal record of the Audit module
/// (<see cref="ILegalRecordStore"/>), deleted 6 years after the last fact it holds.
/// Order matters: the legal record is written first, then Membership (one transaction), Messaging and finally Identity, so a
/// failure half-way is repaired by running it again (the account is only "erased" once Identity says so). Kept on purpose:
/// the anonymised account row (no personal field, so ids in other modules stay valid), the "erased" retention marker,
/// payments of other people that this account paid (without its name, NIF and receipt link), and Stripe webhook rows
/// emptied to <c>{}</c> (their ids stop a late re-delivery from being processed again).
/// </summary>
internal sealed partial class AccountErasureService(
    MembershipDbContext db,
    IIdentityPrivacyApi identity,
    IMessagingApi messaging,
    IAuditLog audit,
    ILegalRecordStore legalRecords,
    PublicMembersCache publicList,
    TimeProvider time,
    ILogger<AccountErasureService> logger)
{
    /// <summary>Kind of the legal record written for an erased account.</summary>
    public const string LegalRecordKind = "erased_account";

    /// <summary>Legal records are kept this many years after the last fact they hold (board decision 2026-12-12).</summary>
    public const int LegalRetentionYears = 6;

    public async Task<ErasureReport> EraseAsync(Guid accountId, string source, string? reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.AccountId == accountId, ct);
        var personal = await identity.ExportAsync(accountId, ct);

        var legalRecordId = await StoreLegalRecordAsync(accountId, member, personal, source, now, ct);

        // Bounce records are keyed by address only: forget every address of the person while the e-mail log still has them.
        string?[] addresses = [personal?.Login?.LoginEmail, personal?.Account.ContactEmail, member?.GuardianEmail];
        var bounces = await messaging.ForgetBouncesAsync(accountId, [.. addresses.OfType<string>()], ct);

        int payments;
        int events;
        bool memberRow;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // The consent history is append-only in the database; this transaction-scoped switch lets the erasure delete it.
            await db.Database.ExecuteSqlRawAsync("SET LOCAL ams.erasure = 'on'", ct);
            payments = await db.Payments.Where(p => p.AccountId == accountId).ExecuteDeleteAsync(ct);

            // Payments this account made for someone else (a guardian paying a ward's fee) belong to that person: they stay,
            // without the payer's name, NIF, receipt link and link to this account.
            await db.Payments
                .Where(p => p.PaidByAccountId == accountId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(p => p.PaidByAccountId, (Guid?)null)
                    .SetProperty(p => p.PayerName, (string?)null)
                    .SetProperty(p => p.PayerNif, (string?)null)
                    .SetProperty(p => p.ReceiptUrl, (string?)null)
                    .SetProperty(p => p.UpdatedAt, now), ct);

            await db.Consents.Where(c => c.AccountId == accountId).ExecuteDeleteAsync(ct);
            await db.Consents.Where(c => c.GivenByAccountId == accountId && c.IpHash != null)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.IpHash, (string?)null), ct);
            await db.Periods.Where(p => p.AccountId == accountId).ExecuteDeleteAsync(ct);
            await db.Subscriptions.Where(s => s.AccountId == accountId).ExecuteDeleteAsync(ct);
            await db.DeletionRequests.Where(r => r.AccountId == accountId).ExecuteDeleteAsync(ct);

            // Raw webhook bodies hold payer names and e-mails; they are only archived (processing re-reads Stripe by id).
            var account = accountId.ToString();
            var customer = member?.StripeCustomerId ?? string.Empty;
#pragma warning disable EF1002 // parameterised through FormattableString
            events = await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE membership.stripe_events SET payload = jsonb_build_object()
                WHERE payload <> jsonb_build_object()
                  AND (position({account} in payload::text) > 0 OR ({customer} <> '' AND position({customer} in payload::text) > 0))
                """,
                ct);
#pragma warning restore EF1002

            memberRow = await db.Members.Where(m => m.AccountId == accountId).ExecuteDeleteAsync(ct) > 0;

            // Other modules delete their own data of the account (League: Familiares requests) when this event is delivered.
            db.Set<OutboxMessage>().Add(OutboxMessage.From(new AccountErased(now, accountId)));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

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

        var report = new ErasureReport(outcome, payments, mails, memberRow, events, bounces, legalRecordId);
        if (outcome == IdentityErasureOutcome.Erased)
        {
            await audit.RecordAsync(
                "account.erased",
                "account",
                accountId.ToString(),
                new
                {
                    source,
                    reason,
                    paymentsDeleted = payments,
                    mailRowsDeleted = mails,
                    memberRowDeleted = memberRow,
                    stripeEventsBlanked = events,
                    bouncesDeleted = bounces,
                    legalRecordId,
                },
                ct);
            LogErased(source, payments, mails);
        }

        return report;
    }

    /// <summary>
    /// Copies what the law requires to keep into an encrypted legal record. Nothing is stored when the account has no
    /// membership fact at all, or when the last one is already older than the retention period.
    /// </summary>
    private async Task<Guid?> StoreLegalRecordAsync(Guid accountId, Member? member, IdentityPersonalData? personal, string source, DateTimeOffset now, CancellationToken ct)
    {
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.AccountId == accountId || p.PaidByAccountId == accountId)
            .OrderBy(p => p.PaidAt)
            .ToListAsync(ct);
        var periods = await db.Periods.AsNoTracking().Where(p => p.AccountId == accountId).OrderBy(p => p.StartsAt).ToListAsync(ct);
        var consents = await db.Consents.AsNoTracking().Where(c => c.AccountId == accountId).OrderBy(c => c.GivenAt).ToListAsync(ct);

        DateTimeOffset[] facts =
        [
            .. payments.Select(p => p.PaidAt),
            .. periods.Select(p => p.ClosedAt is { } closed && closed < p.EndsAt ? closed : p.EndsAt),
            .. consents.Select(c => c.GivenAt),
        ];
        if (facts.Length == 0)
        {
            return null;
        }

        var keepUntil = facts.Max().AddYears(LegalRetentionYears);
        if (keepUntil <= now)
        {
            return null;
        }

        var record = new
        {
            accountId,
            erasedAt = now,
            source,
            person = new
            {
                firstName = personal?.Account.FirstName,
                lastName = personal?.Account.LastName,
                birthDate = personal?.Account.BirthDate,
                nif = member?.Nif,
                historicalSince = member?.HistoricalSince,
            },
            guardian = member?.GuardianName is null ? null : new { fullName = member.GuardianName, nif = member.GuardianNif },
            periods = periods.Select(p => new { p.StartsAt, p.EndsAt, p.Cause, p.ClosedAt, p.EndCause }),
            payments = payments.Select(p => new
            {
                forAccountId = p.AccountId,
                p.PaidAt,
                p.Kind,
                p.Source,
                p.Method,
                p.Status,
                p.Currency,
                p.AmountGross,
                p.StripeFee,
                p.AmountNet,
                p.TaxAmount,
                p.RefundedAmount,
                p.ReceiptNumber,
                p.StripeInvoiceId,
                p.StripeChargeId,
                p.PayerName,
                p.PayerNif,
            }),
            consents = consents.Select(c => new { c.Type, c.Granted, c.TextVersion, c.GivenAt, c.GivenByGuardian }),
        };
        return await legalRecords.StoreAsync("account", accountId.ToString(), LegalRecordKind, record, keepUntil, ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account erased (source {Source}): {Payments} payment(s) and {Mails} e-mail log row(s) deleted")]
    private partial void LogErased(string source, int payments, int mails);
}
