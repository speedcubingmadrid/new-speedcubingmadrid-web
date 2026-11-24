using Ams.Identity.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ams.Membership.Privacy;

/// <summary>
/// Builds the "Mis datos" export (art. 15 and 20 GDPR): every personal datum Identity, Membership and Messaging hold about the
/// account, including the guardian data stored about it. Only the caller's own account: the id always comes from the session.
/// Not exported: password hash, TOTP secret and tokens (secrets, not personal data), IP hashes, other people's data, the raw
/// audit log (kept for security and accountability) and e-mail addresses/subjects/bodies of past mails (metadata only).
/// </summary>
internal sealed class PersonalDataExportService(MembershipDbContext db, IIdentityPrivacyApi identity, IMessagingApi messaging, TimeProvider time)
{
    public const int SchemaVersion = 1;

    private const string About =
        "Datos personales que la web de la Asociación Madrileña de Speedcubing guarda sobre tu cuenta. " +
        "No incluye contraseñas, secretos de acceso ni el registro de auditoría de seguridad.";

    public async Task<PersonalDataExport?> BuildAsync(Guid accountId, CancellationToken ct)
    {
        var identityData = await identity.ExportAsync(accountId, ct);
        if (identityData is null)
        {
            return null;
        }

        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.AccountId == accountId, ct);
        var consents = await db.Consents.AsNoTracking().Where(c => c.AccountId == accountId).OrderBy(c => c.GivenAt).ToListAsync(ct);
        var givenForOthers = await db.Consents.AsNoTracking().Where(c => c.GivenByAccountId == accountId && c.AccountId != accountId).OrderBy(c => c.GivenAt).ToListAsync(ct);
        var periods = await db.Periods.AsNoTracking().Where(p => p.AccountId == accountId).OrderBy(p => p.StartsAt).ToListAsync(ct);
        var subscriptions = await db.Subscriptions.AsNoTracking().Where(s => s.AccountId == accountId).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var payments = await db.Payments.AsNoTracking().Where(p => p.AccountId == accountId).OrderBy(p => p.PaidAt).ToListAsync(ct);
        var madeForOthers = await db.Payments.AsNoTracking().Where(p => p.PaidByAccountId == accountId && p.AccountId != accountId).OrderBy(p => p.PaidAt).ToListAsync(ct);
        var requests = await db.DeletionRequests.AsNoTracking().Where(r => r.AccountId == accountId).OrderBy(r => r.RequestedAt).ToListAsync(ct);
        var mails = await messaging.GetAccountMailHistoryAsync(accountId, ct);

        var membership = new MembershipExport(
            new ProfileExport(member?.Nif, member?.Phone, member?.Level, member?.Source, member?.HistoricalSince, member?.StripeCustomerId, member?.CreatedAt, member?.UpdatedAt),
            member is { HasGuardianData: true }
                ? new GuardianExport(member.GuardianName, member.GuardianNif, member.GuardianEmail, member.GuardianPhone, member.GuardianKeptAt)
                : null,
            [.. consents.Select(ToConsent)],
            [.. givenForOthers.Select(ToConsent)],
            [.. periods.Select(p => new PeriodExport(p.StartsAt, p.EndsAt, p.Cause, p.ClosedAt, p.EndCause))],
            [.. subscriptions.Select(s => new SubscriptionExport(s.Status, s.CancelAtPeriodEnd, s.CurrentPeriodEnd, s.EndedAt, s.CreatedAt))],
            [.. payments.Select(ToPayment)],
            [.. madeForOthers.Select(ToPayment)]);

        return new PersonalDataExport(
            SchemaVersion,
            time.GetUtcNow(),
            About,
            identityData,
            membership,
            mails,
            [.. requests.Select(r => new DeletionRequestExport(r.RequestedAt, r.Reason, r.Status, r.HandledAt, r.Outcome))]);
    }

    private static ConsentExport ToConsent(Consent c) => new(c.Type, c.Granted, c.TextVersion, c.GivenByGuardian, c.GivenAt);

    private static PaymentExport ToPayment(Payment p) => new(
        p.PaidAt, p.Kind, p.Source, p.Method, p.AmountGross, p.StripeFee, p.AmountNet, p.Currency, p.TaxRate, p.TaxAmount, p.RefundedAmount,
        p.Status, p.ReceiptNumber, p.ReceiptUrl, p.PayerName, p.PayerNif);
}
