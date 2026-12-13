namespace Ams.Messaging.Contracts;

/// <summary>An outgoing email. Bodies are Spanish product text written by the caller. <paramref name="ReplyTo"/> is optional.</summary>
public sealed record EmailMessage(IReadOnlyList<string> To, string Subject, string TextBody, string? HtmlBody = null, string? ReplyTo = null);

/// <summary>
/// Sends email. Implementations: file/SMTP (development), Gmail API (<c>Mail:Transport=Gmail</c>, M2.10). In Staging the registered instance is wrapped
/// by an allow-list decorator so test data never mails real people.
/// </summary>
public interface IEmailTransport
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}
