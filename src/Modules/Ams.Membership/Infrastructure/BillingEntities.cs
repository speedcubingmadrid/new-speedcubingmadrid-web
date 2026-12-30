namespace Ams.Membership.Infrastructure;

/// <summary>Allowed values of the string columns of the billing tables (mirrored by check constraints).</summary>
internal static class BillingValues
{
    // membership_periods.cause: how the period started.
    public const string CauseJoin = "join";
    public const string CauseRenewal = "renewal";
    public const string CauseManual = "manual";
    public const string CauseMigrated = "migrated";

    // membership_periods.end_cause: why a period was closed before or at its end (null while open).
    public const string EndExpired = "expired";
    public const string EndCancelled = "cancelled";
    public const string EndTerminated = "terminated";

    // payments.kind / source / status
    public const string KindMembership = "membership";
    public const string KindDonation = "donation";
    public const string SourceStripe = "stripe";
    public const string SourceManual = "manual";
    public const string PaymentPaid = "paid";
    public const string PaymentPartiallyRefunded = "partially_refunded";
    public const string PaymentRefunded = "refunded";
    public const string PaymentFailed = "failed";
}

/// <summary>
/// One paid year of membership (membership.membership_periods). Renewals add a new contiguous row, they do not stretch the
/// previous one. <see cref="EndsAt"/> is exclusive. A period is closed (<see cref="ClosedAt"/>) by the expiry job at its
/// end or by the board earlier; an early close also truncates <see cref="EndsAt"/> to the close instant.
/// </summary>
internal sealed class MembershipPeriod
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public DateTimeOffset StartsAt { get; set; }

    public DateTimeOffset EndsAt { get; set; }

    /// <summary><c>join</c>, <c>renewal</c>, <c>manual</c> or <c>migrated</c>.</summary>
    public string Cause { get; set; } = string.Empty;

    /// <summary>Payment that opened the period (same schema, informational; no FK so a payment row can be corrected freely).</summary>
    public Guid? PaymentId { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary><c>expired</c>, <c>cancelled</c> or <c>terminated</c> (board); null while open.</summary>
    public string? EndCause { get; set; }

    /// <summary>Reason typed by the board for a manual termination.</summary>
    public string? EndReason { get; set; }

    /// <summary>When the 30-day renewal notice for this period was queued (idempotency of the reminder job).</summary>
    public DateTimeOffset? RenewalReminderSentAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public uint Version { get; set; }
}

/// <summary>Local copy of a Stripe subscription (membership.subscriptions), refreshed from Stripe by the webhook handlers.</summary>
internal sealed class Subscription
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string StripeCustomerId { get; set; } = string.Empty;

    public string StripeSubscriptionId { get; set; } = string.Empty;

    /// <summary>Stripe status: <c>trialing</c>, <c>active</c>, <c>past_due</c>, <c>canceled</c>, <c>unpaid</c>, ...</summary>
    public string Status { get; set; } = string.Empty;

    public bool CancelAtPeriodEnd { get; set; }

    /// <summary>End of the current Stripe billing period (from the subscription items, Q-006).</summary>
    public DateTimeOffset? CurrentPeriodEnd { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public DateTimeOffset? LastPaymentFailedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public uint Version { get; set; }
}

/// <summary>
/// A collected payment with the fiscal data read from Stripe (membership.payments). Amounts are in euros with two
/// decimals (Stripe cents / 100). Rows are created by the webhook handlers or by a manual grant.
/// </summary>
internal sealed class Payment
{
    public Guid Id { get; set; }

    /// <summary>The member the payment is for.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The guardian account that paid, when it is not the member.</summary>
    public Guid? PaidByAccountId { get; set; }

    /// <summary><c>membership</c> or <c>donation</c>.</summary>
    public string Kind { get; set; } = BillingValues.KindMembership;

    /// <summary><c>stripe</c> or <c>manual</c>.</summary>
    public string Source { get; set; } = BillingValues.SourceStripe;

    /// <summary>Manual payments only: <c>cash</c>, <c>transfer</c>, <c>bizum</c>, ...</summary>
    public string? Method { get; set; }

    public string? StripeInvoiceId { get; set; }

    public string? StripeChargeId { get; set; }

    public string? StripePaymentIntentId { get; set; }

    public string? StripeBalanceTransactionId { get; set; }

    public string? ReceiptNumber { get; set; }

    public string? ReceiptUrl { get; set; }

    public decimal AmountGross { get; set; }

    public decimal StripeFee { get; set; }

    public decimal AmountNet { get; set; }

    public string Currency { get; set; } = "eur";

    /// <summary>Tax rate in percent, null when no tax applies.</summary>
    public decimal? TaxRate { get; set; }

    public decimal TaxAmount { get; set; }

    public decimal RefundedAmount { get; set; }

    /// <summary>When Stripe last reported a refund of this payment (null: never refunded, or refunded before this column existed). The VAT report counts the refund in the period of this date.</summary>
    public DateTimeOffset? RefundedAt { get; set; }

    public string? PayerName { get; set; }

    /// <summary>Payer tax id (encrypted, purpose <c>Ams.Membership.payments.payer_nif</c>).</summary>
    public string? PayerNif { get; set; }

    public DateTimeOffset PaidAt { get; set; }

    /// <summary><c>paid</c>, <c>partially_refunded</c>, <c>refunded</c> or <c>failed</c>.</summary>
    public string Status { get; set; } = BillingValues.PaymentPaid;

    /// <summary>Board member that recorded a manual payment.</summary>
    public Guid? RecordedByAccountId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A received Stripe webhook (membership.stripe_events). The primary key is Stripe's event id: a duplicate insert is a replay.</summary>
internal sealed class StripeEvent
{
    public string Id { get; set; } = string.Empty;

    public string Type { get; set; } = string.Empty;

    /// <summary>Raw JSON body, stored as <c>jsonb</c>.</summary>
    public string Payload { get; set; } = "{}";

    public DateTimeOffset ReceivedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// An address the web itself put in a Google Group (membership.group_sync_addresses): only these are ever removed by the
/// sync, so addresses the board adds by hand stay. Personal data (an e-mail address).
/// </summary>
internal sealed class GroupSyncAddress
{
    public string GroupEmail { get; set; } = string.Empty;

    /// <summary>Lower case.</summary>
    public string Email { get; set; } = string.Empty;

    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>One run of the members' Google Group sync (membership.group_sync_runs): counts only, no addresses.</summary>
internal sealed class GroupSyncRun
{
    public Guid Id { get; set; }

    public string GroupEmail { get; set; } = string.Empty;

    public DateTimeOffset RunAt { get; set; }

    public int Added { get; set; }

    public int Removed { get; set; }

    public int Failed { get; set; }

    /// <summary>Why the run stopped or skipped the removals (no addresses), null when it went through.</summary>
    public string? Error { get; set; }
}
