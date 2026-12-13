namespace Ams.Messaging.Domain;

/// <summary>
/// One failed recipient read from a delivery-failure notice in the sender's mailbox (<c>messaging.email_bounces</c>).
/// <see cref="Recipient"/> is encrypted at rest. A notice in which no recipient could be read is stored once with a null
/// recipient, so it is not downloaded again.
/// </summary>
internal sealed class EmailBounce
{
    public Guid Id { get; set; }

    /// <summary>Gmail id of the notice (not unique: one notice can name several recipients).</summary>
    public string GmailMessageId { get; set; } = string.Empty;

    /// <summary>Failed address, lower-case (encrypted); null when the notice could not be parsed.</summary>
    public string? Recipient { get; set; }

    /// <summary>DSN status code (<c>5.1.1</c> = no such user); null when only <c>X-Failed-Recipients</c> was present.</summary>
    public string? Status { get; set; }

    /// <summary><c>true</c> for a permanent failure (status 5.x.x, or no status at all).</summary>
    public bool Permanent { get; set; }

    /// <summary>Date of the notice.</summary>
    public DateTimeOffset BouncedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
