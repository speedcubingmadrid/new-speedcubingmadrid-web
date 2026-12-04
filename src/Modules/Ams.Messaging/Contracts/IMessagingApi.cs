namespace Ams.Messaging.Contracts;

/// <summary>One e-mail the system sent (or tried to send) about an account. Metadata only: never addresses, subjects or bodies.</summary>
public sealed record MailHistoryEntry(string Template, string Category, string Status, DateTimeOffset CreatedAt, DateTimeOffset? SentAt);

/// <summary>Public surface of the Messaging module (queries/commands other modules may call): data-protection hooks on <c>email_log</c>.</summary>
public interface IMessagingApi
{
    /// <summary>E-mail log metadata of an account (template, category, status, dates), oldest first. For the "Mis datos" export.</summary>
    Task<IReadOnlyList<MailHistoryEntry>> GetAccountMailHistoryAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Erasure: blanks recipients, subject, reply-to and model of every log row of the account. Mails still <c>queued</c> are
    /// closed as <c>skipped</c> so they are never sent. Idempotent. Returns how many rows changed.
    /// </summary>
    Task<int> ScrubAccountAsync(Guid accountId, CancellationToken cancellationToken = default);
}
