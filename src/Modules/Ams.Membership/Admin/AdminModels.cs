using Ams.Membership.Domain;

namespace Ams.Membership.Admin;

/// <summary>A failed admin command: HTTP status, stable <c>code</c> and a Spanish title for the panel.</summary>
internal sealed record AdminError(int Status, string Code, string Title);

/// <summary>Value or <see cref="AdminError"/>.</summary>
internal sealed record AdminResult<T>(T? Value, AdminError? Error)
{
    public static AdminResult<T> Ok(T value) => new(value, null);

    public static AdminResult<T> Fail(int status, string code, string title) => new(default, new AdminError(status, code, title));

    public bool IsOk => Error is null;
}

/// <summary>Who performs an admin command: the e-mail of the admin (audit) and, when it matches a member account, that account (<c>recorded_by</c>).</summary>
internal sealed record AdminActor(string? Email, Guid? AccountId);

/// <summary>Filters shared by the member list and the export.</summary>
internal sealed record MemberFilter(
    string? State = null,
    string? Origin = null,
    bool? Minor = null,
    DateOnly? JoinedFrom = null,
    DateOnly? JoinedTo = null,
    string? Q = null);

/// <summary>Membership facts of one account, without any identity data (names come from Identity).</summary>
internal sealed record MemberRow(
    Guid AccountId,
    MembershipState State,
    DateOnly MemberSince,
    DateOnly MemberUntil,
    DateOnly CurrentPeriodStart,
    bool RenewsAutomatically,
    string Origin,
    string? Level,
    DateTimeOffset FirstStart,
    DateTimeOffset LastEnd);

internal sealed record MemberListItem(
    Guid AccountId,
    string FirstName,
    string LastName,
    string Username,
    string Email,
    string State,
    DateOnly MemberSince,
    DateOnly MemberUntil,
    bool RenewsAutomatically,
    bool IsMinor,
    string Origin);

internal sealed record DashboardResponse(
    int ActiveMembers,
    int ScheduledCancellations,
    int PaymentPending,
    int JoinedLast30Days,
    int EndedLast30Days,
    int Minors,
    int PendingDeletionRequests = 0);

internal sealed record PeriodItem(
    Guid Id,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Cause,
    DateTimeOffset? ClosedAt,
    string? EndCause,
    string? EndReason);

internal sealed record PaymentItem(
    Guid Id,
    DateTimeOffset PaidAt,
    string Kind,
    decimal Amount,
    decimal Fee,
    decimal Net,
    string Status,
    decimal RefundedAmount,
    string Source,
    string? Method,
    string? ReceiptUrl);

internal sealed record ConsentItem(string Type, bool Granted, string TextVersion, bool GivenByGuardian, DateTimeOffset GivenAt);

internal sealed record ConsentsSection(IReadOnlyList<ConsentItem> Current, IReadOnlyList<ConsentItem> History);

internal sealed record SubscriptionItem(string Status, bool CancelAtPeriodEnd, DateTimeOffset? CurrentPeriodEnd);

internal sealed record MemberFileResponse(
    Guid AccountId,
    string State,
    DateOnly? HistoricalSince,
    string? HistoricalSinceReason,
    DateOnly? FirstPeriodStart,
    string? Level,
    string? Source,
    bool TerminationScheduled,
    IReadOnlyList<PeriodItem> Periods,
    IReadOnlyList<PaymentItem> Payments,
    ConsentsSection Consents,
    bool HasNif,
    bool HasPhone,
    bool HasGuardian,
    SubscriptionItem? Subscription,
    string Version);

internal sealed record RevealBody(string[]? Fields = null, string? Reason = null);

internal sealed record GuardianReveal(string? Name, string? Nif, string? Email, string? Phone);

internal sealed record RevealResponse(string? Nif, string? Phone, GuardianReveal? Guardian);

internal sealed record HistoricalSinceBody(DateOnly? Date = null, string? Reason = null, string? Version = null);

internal sealed record HistoricalSinceResponse(DateOnly Date, string Version);

internal sealed record ManualMembershipBody(DateOnly? PaidOn = null, decimal? Amount = null, string? Method = null, string? Note = null, bool SendWelcome = false);

internal sealed record ManualMembershipResponse(Guid PeriodId, Guid PaymentId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool Renewal, bool WelcomeQueued);

internal sealed record TerminateBody(string? Effective = null, string? Reason = null, string? StripeAction = null, bool SendEmail = false);

internal sealed record TerminateResponse(string Effective, bool StripeCancelled, DateTimeOffset EndsAt);

internal sealed record ResendWelcomeResponse(bool Queued);

internal sealed record ExportBody(
    string? Format = null,
    string[]? Columns = null,
    bool IncludeSensitive = false,
    string? Reason = null,
    string? State = null,
    string? Origin = null,
    bool? Minor = null,
    DateOnly? JoinedFrom = null,
    DateOnly? JoinedTo = null,
    string? Q = null);
