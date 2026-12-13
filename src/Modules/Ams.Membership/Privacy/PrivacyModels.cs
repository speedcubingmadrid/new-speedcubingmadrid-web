using Ams.Identity.Contracts;
using Ams.Messaging.Contracts;

namespace Ams.Membership.Privacy;

/// <summary>Everything the system holds about one account, as exported by <c>GET /api/me/export</c>. Personal data: never log it.</summary>
internal sealed record PersonalDataExport(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    string About,
    IdentityPersonalData Identity,
    MembershipExport Membership,
    IReadOnlyList<MailHistoryEntry> Emails,
    IReadOnlyList<DeletionRequestExport> DeletionRequests);

internal sealed record MembershipExport(
    ProfileExport Profile,
    GuardianExport? Guardian,
    IReadOnlyList<ConsentExport> Consents,
    IReadOnlyList<ConsentExport> ConsentsGivenForOthers,
    IReadOnlyList<PeriodExport> Periods,
    IReadOnlyList<SubscriptionExport> Subscriptions,
    IReadOnlyList<PaymentExport> Payments,
    IReadOnlyList<PaymentExport> PaymentsMadeForOthers);

internal sealed record ProfileExport(
    string? Nif,
    string? Phone,
    string? Level,
    string? Source,
    DateOnly? HistoricalSince,
    string? StripeCustomerId,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? UpdatedAt);

/// <summary>Data of the guardian of a minor (stored about the member, and personal data of the guardian).</summary>
internal sealed record GuardianExport(string? FullName, string? Nif, string? Email, string? Phone, DateTimeOffset? KeptSince);

internal sealed record ConsentExport(string Type, bool Granted, string TextVersion, bool GivenByGuardian, DateTimeOffset GivenAt);

internal sealed record PeriodExport(DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Cause, DateTimeOffset? ClosedAt, string? EndCause);

internal sealed record SubscriptionExport(string Status, bool CancelAtPeriodEnd, DateTimeOffset? CurrentPeriodEnd, DateTimeOffset? EndedAt, DateTimeOffset CreatedAt);

internal sealed record PaymentExport(
    DateTimeOffset PaidAt,
    string Kind,
    string Source,
    string? Method,
    decimal AmountGross,
    decimal StripeFee,
    decimal AmountNet,
    string Currency,
    decimal? TaxRate,
    decimal TaxAmount,
    decimal RefundedAmount,
    string Status,
    string? ReceiptNumber,
    string? ReceiptUrl,
    string? PayerName,
    string? PayerNif);

internal sealed record DeletionRequestExport(DateTimeOffset RequestedAt, string? Reason, string Status, DateTimeOffset? HandledAt, string? Outcome);

// ---- API shapes of the deletion-request endpoints ----

internal sealed record DeletionRequestBody(string? Reason = null);

internal sealed record MyDeletionRequestResponse(string Status, Guid? Id, DateTimeOffset? RequestedAt);

internal sealed record DeletionRequestItem(
    Guid Id,
    Guid AccountId,
    string? FirstName,
    string? LastName,
    string? Username,
    DateTimeOffset RequestedAt,
    bool HasReason,
    string Status,
    DateTimeOffset? HandledAt,
    string? Outcome,
    bool AccountErased);

internal sealed record DeletionRequestDetail(DeletionRequestItem Request, string? Reason, string? HandledNote);

internal sealed record ResolveRequestBody(string? Outcome = null, string? Note = null);

internal sealed record ResolveRequestResponse(string Status, string Outcome);

internal sealed record EraseAccountBody(string? Confirm = null, string? Reason = null);

internal sealed record EraseAccountResponse(bool Erased, int PaymentsDeleted, int MailRowsDeleted, bool MemberRowDeleted, bool LegalRecordKept);
