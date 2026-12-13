using Ams.Google;
using Ams.Messaging.Contracts;
using MimeKit;

namespace Ams.Messaging.Infrastructure;

/// <summary>Builds the RFC 5322 message of an <see cref="EmailMessage"/> (MimeKit): headers, plain text and optional HTML.</summary>
internal static class EmailMime
{
    public static MimeMessage Build(EmailMessage message, MailOptions options, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(options.FromName, options.From));
        foreach (var to in message.To)
        {
            mime.To.Add(MailboxAddress.Parse(to));
        }

        // Replies go to a person (the sender of a contact message) or, by default, to the board's notifications group.
        var replyTo = message.ReplyTo ?? (string.IsNullOrWhiteSpace(options.DefaultReplyTo) ? null : options.DefaultReplyTo);
        if (replyTo is not null)
        {
            mime.ReplyTo.Add(MailboxAddress.Parse(replyTo));
        }

        mime.Subject = message.Subject;
        mime.Date = now;
        mime.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(DomainOf(options.From));
        // RFC 3834: automatic mail; well-behaved autoresponders (vacation replies) do not answer it.
        mime.Headers.Add("Auto-Submitted", "auto-generated");

        var body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody };
        mime.Body = body.ToMessageBody();
        return mime;
    }

    public static byte[] ToBytes(MimeMessage message)
    {
        using var stream = new MemoryStream();
        message.WriteTo(FormatOptions.Default, stream);
        return stream.ToArray();
    }

    private static string DomainOf(string address)
    {
        var at = address.LastIndexOf('@');
        return at >= 0 ? address[(at + 1)..] : "localhost";
    }
}

/// <summary>
/// Production/staging transport (M2.10): sends through the Gmail API as <see cref="MailOptions.From"/> (a Workspace user,
/// impersonated by the service account with the <c>gmail.send</c> scope). Errors surface as <see cref="GoogleApiException"/>,
/// which the send job retries.
/// </summary>
internal sealed class GmailEmailTransport(IGmailClient gmail, MailOptions options, TimeProvider time) : IEmailTransport
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var mime = EmailMime.Build(message, options, time.GetUtcNow());
        await gmail.SendAsync(options.From, EmailMime.ToBytes(mime), cancellationToken);
    }
}
