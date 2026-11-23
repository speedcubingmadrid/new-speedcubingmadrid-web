namespace Ams.Membership.Infrastructure;

/// <summary>
/// Profile data of an account kept by Membership (membership.members, D-009). One row per account, created lazily on the
/// first profile or guardian write. Sensitive columns are encrypted with Data Protection (one purpose per column).
/// </summary>
internal sealed class Member
{
    public Guid AccountId { get; set; }

    public string? Nif { get; set; }

    public string? Phone { get; set; }

    public string? GuardianName { get; set; }

    public string? GuardianNif { get; set; }

    public string? GuardianEmail { get; set; }

    public string? GuardianPhone { get; set; }

    /// <summary>Set when the member (now 18+) chose to keep the guardian data. Deleting the data clears the columns instead.</summary>
    public DateTimeOffset? GuardianKeptAt { get; set; }

    /// <summary>Board-editable "member since" (set by the payments milestone, M3).</summary>
    public DateOnly? HistoricalSince { get; set; }

    /// <summary>Reason typed by the board when it edits <see cref="HistoricalSince"/>.</summary>
    public string? HistoricalSinceReason { get; set; }

    /// <summary>Stripe customer reused by every checkout of this account (one per member, M3).</summary>
    public string? StripeCustomerId { get; set; }

    /// <summary>The Stripe customer was created with the guardian's e-mail (the member was a minor). Cleared once it no longer carries it (adult-payer notice, M3.9).</summary>
    public bool CustomerInGuardianName { get; set; }

    /// <summary>Last Checkout session opened by the member (resume and abandoned-checkout reminders, M3).</summary>
    public string? CheckoutSessionId { get; set; }

    public DateTimeOffset? CheckoutStartedAt { get; set; }

    /// <summary>When the 24 h abandoned-payment reminder was queued for the current checkout (cleared with a new checkout).</summary>
    public DateTimeOffset? CheckoutReminder24hSentAt { get; set; }

    /// <summary>When the 7 day abandoned-payment reminder was queued for the current checkout.</summary>
    public DateTimeOffset? CheckoutReminder7dSentAt { get; set; }

    /// <summary><c>socio</c> or <c>fundador</c> (M3).</summary>
    public string? Level { get; set; }

    /// <summary><c>stripe</c>, <c>manual</c> or <c>migrated</c> (M3).</summary>
    public string? Source { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public bool HasGuardianData => GuardianName is not null;
}

/// <summary>One answer in the append-only consent history (membership.consents). Rows are never updated or deleted.</summary>
internal sealed class Consent
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string Type { get; set; } = string.Empty;

    public bool Granted { get; set; }

    public string TextVersion { get; set; } = string.Empty;

    /// <summary>The account that pressed the button: the person themselves or (later) a guardian's own account.</summary>
    public Guid GivenByAccountId { get; set; }

    /// <summary>The subject was under 14 when answering, so the answer is the guardian's.</summary>
    public bool GivenByGuardian { get; set; }

    public DateTimeOffset GivenAt { get; set; }

    /// <summary>SHA-256 of the client IP (never the address).</summary>
    public string? IpHash { get; set; }
}
