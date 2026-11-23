namespace Ams.Messaging.Domain;

/// <summary>Lifecycle of a queued e-mail. <c>Skipped</c> is reserved for mails a rule decided not to send.</summary>
internal static class EmailStatus
{
    public const string Queued = "queued";
    public const string Sent = "sent";
    public const string Failed = "failed";
    public const string Skipped = "skipped";
}

/// <summary>
/// One row of <c>messaging.email_log</c>: the queue entry and, afterwards, the audit trail of a templated e-mail.
/// <see cref="Recipients"/>, <see cref="Subject"/>, <see cref="ReplyTo"/> and <see cref="ModelJson"/> are encrypted at rest
/// (they carry addresses and personal data); the other columns never hold personal data.
/// </summary>
internal sealed class EmailLog
{
    public Guid Id { get; set; }

    public string Template { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public Guid? AccountId { get; set; }

    /// <summary>JSON array of addresses (encrypted).</summary>
    public string Recipients { get; set; } = "[]";

    /// <summary>Subject template as given by the caller (encrypted: it may contain names).</summary>
    public string Subject { get; set; } = string.Empty;

    public string? ReplyTo { get; set; }

    /// <summary>JSON of the template model (encrypted).</summary>
    public string ModelJson { get; set; } = "{}";

    public string Status { get; set; } = EmailStatus.Queued;

    public int Attempts { get; set; }

    /// <summary>Exception type name of the last failure; never addresses or content.</summary>
    public string? LastError { get; set; }

    public string? DeduplicationKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    /// <summary>When the personal columns were blanked by an erasure or the retention job (D-055); null while they may still hold content.</summary>
    public DateTimeOffset? ScrubbedAt { get; set; }
}
