using System.Net.Mail;
using System.Text;
using Ams.Messaging.Contracts;
using Microsoft.Extensions.Logging;

namespace Ams.Messaging.Infrastructure;

internal sealed class MailOptions
{
    public const string SectionName = "Mail";

    public const string GmailTransport = "Gmail";

    /// <summary>File (default), Smtp (development) or Gmail (staging and production, needs the Google service account).</summary>
    public string Transport { get; set; } = "File";

    /// <summary>
    /// Sender address. With Gmail it is the Workspace user the service account impersonates (no "Send as" alias needed),
    /// and its mailbox receives the bounce notices.
    /// </summary>
    public string From { get; set; } = "no-reply@speedcubingmadrid.org";

    /// <summary>Display name of the sender.</summary>
    public string FromName { get; set; } = "Asociación Madrileña de Speedcubing";

    /// <summary>Reply-To when the message has none: replies reach the board's notifications group, not the unattended sender.</summary>
    public string DefaultReplyTo { get; set; } = "notificaciones-web@speedcubingmadrid.org";

    /// <summary>Directory used by the File transport.</summary>
    public string FileDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "ams-mail");

    public string SmtpHost { get; set; } = "localhost";

    public int SmtpPort { get; set; } = 1025;

    /// <summary>Comma separated addresses (user@host) or domains (@host) allowed to receive mail in Staging.</summary>
    public string AllowList { get; set; } = string.Empty;
}

/// <summary>Development transport: writes each message to a text file.</summary>
internal sealed class FileEmailTransport(MailOptions options, TimeProvider time) : IEmailTransport
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        Directory.CreateDirectory(options.FileDirectory);
        var path = Path.Combine(options.FileDirectory, $"{time.GetUtcNow():yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}.txt");
        var builder = new StringBuilder()
            .Append("From: ").AppendLine(options.From)
            .Append("To: ").AppendLine(string.Join(", ", message.To))
            .Append("Subject: ").AppendLine(message.Subject);
        if (message.ReplyTo is not null)
        {
            builder.Append("Reply-To: ").AppendLine(message.ReplyTo);
        }

        var content = builder
            .AppendLine()
            .AppendLine(message.TextBody)
            .ToString();
        await File.WriteAllTextAsync(path, content, Encoding.UTF8, cancellationToken);
    }
}

/// <summary>Development transport for Mailpit or any plain SMTP server (no TLS, no auth).</summary>
internal sealed class SmtpEmailTransport(MailOptions options) : IEmailTransport
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var mail = new MailMessage { From = new MailAddress(options.From), Subject = message.Subject, Body = message.TextBody };
        if (message.ReplyTo is not null)
        {
            mail.ReplyToList.Add(new MailAddress(message.ReplyTo));
        }

        foreach (var to in message.To)
        {
            mail.To.Add(to);
        }

        if (message.HtmlBody is not null)
        {
            mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.HtmlBody, null, "text/html"));
        }

        using var client = new SmtpClient(options.SmtpHost, options.SmtpPort);
        await client.SendMailAsync(mail, cancellationToken);
    }
}

/// <summary>Staging guard: only addresses/domains on the allow list receive mail; the others are dropped and logged.</summary>
internal sealed partial class AllowListEmailTransport(IEmailTransport inner, string allowList, ILogger<AllowListEmailTransport> logger)
    : IEmailTransport
{
    private readonly string[] _entries = allowList
        .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.ToUpperInvariant())
        .ToArray();

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var allowed = message.To.Where(IsAllowed).ToList();
        var dropped = message.To.Count - allowed.Count;
        if (dropped > 0)
        {
            LogDropped(dropped, message.Subject);
        }

        if (allowed.Count == 0)
        {
            return;
        }

        await inner.SendAsync(message with { To = allowed }, cancellationToken);
    }

    internal bool IsAllowed(string address)
    {
        var normalized = address.Trim().ToUpperInvariant();
        var at = normalized.LastIndexOf('@');
        var domain = at >= 0 ? normalized[at..] : normalized;
        return _entries.Any(e => e == normalized || e == domain);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Staging allow-list dropped {Count} recipient(s) of '{Subject}'")]
    private partial void LogDropped(int count, string subject);
}
