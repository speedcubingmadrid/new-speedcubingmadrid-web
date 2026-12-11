using System.Text;
using Ams.Google;
using Ams.Messaging.Application;
using Ams.Messaging.Contracts;
using Ams.Messaging.Infrastructure;
using Microsoft.Extensions.Time.Testing;
using MimeKit;

namespace Ams.Messaging.Tests;

/// <summary>The Gmail transport's MIME and the parsing of delivery-failure notices (no network: <see cref="RecordingGmail"/>).</summary>
public sealed class GmailTransportTests
{
    internal sealed class RecordingGmail : IGmailClient
    {
        public List<(string Sender, byte[] Raw)> Sent { get; } = [];

        public Task SendAsync(string sender, byte[] rawMessage, CancellationToken cancellationToken = default)
        {
            Sent.Add((sender, rawMessage));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListMessageIdsAsync(string user, string query, int max, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<byte[]> GetRawMessageAsync(string user, string messageId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static MimeMessage Load(byte[] raw)
    {
        using var stream = new MemoryStream(raw);
        return MimeMessage.Load(stream);
    }

    private static async Task<MimeMessage> SendAsync(EmailMessage message)
    {
        var gmail = new RecordingGmail();
        var transport = new GmailEmailTransport(gmail, new MailOptions(), new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero)));
        await transport.SendAsync(message);
        var (sender, raw) = Assert.Single(gmail.Sent);
        Assert.Equal("no-reply@speedcubingmadrid.org", sender);
        return Load(raw);
    }

    [Fact]
    public async Task The_message_has_the_sender_name_spanish_subject_both_bodies_and_auto_submitted()
    {
        var mime = await SendAsync(new EmailMessage(["ana@example.org"], "Confirma tu correo, María", "Hola María", "<p>Hola <b>María</b></p>"));

        var from = Assert.IsType<MailboxAddress>(Assert.Single(mime.From));
        Assert.Equal("no-reply@speedcubingmadrid.org", from.Address);
        Assert.Equal("Asociación Madrileña de Speedcubing", from.Name);
        Assert.Equal("ana@example.org", Assert.IsType<MailboxAddress>(Assert.Single(mime.To)).Address);
        Assert.Equal("Confirma tu correo, María", mime.Subject);
        Assert.Equal("auto-generated", mime.Headers["Auto-Submitted"]);
        Assert.EndsWith("@speedcubingmadrid.org", mime.MessageId, StringComparison.Ordinal);
        Assert.Contains("Hola María", mime.TextBody, StringComparison.Ordinal);
        Assert.Contains("<b>María</b>", mime.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replies_go_to_the_notifications_group_unless_the_message_sets_reply_to()
    {
        var automatic = await SendAsync(new EmailMessage(["ana@example.org"], "Aviso", "texto"));
        Assert.Equal("notificaciones-web@speedcubingmadrid.org", Assert.IsType<MailboxAddress>(Assert.Single(automatic.ReplyTo)).Address);

        var contact = await SendAsync(new EmailMessage(["notificaciones-web@speedcubingmadrid.org"], "[Contacto web] Hola", "texto", ReplyTo: "persona@example.org"));
        Assert.Equal("persona@example.org", Assert.IsType<MailboxAddress>(Assert.Single(contact.ReplyTo)).Address);
    }

    [Fact]
    public async Task A_header_injection_attempt_in_the_subject_stays_inside_the_subject()
    {
        var mime = await SendAsync(new EmailMessage(["ana@example.org"], "Hola\r\nBcc: victim@example.org", "texto"));
        Assert.Empty(mime.Bcc);
        Assert.Null(mime.Headers["Bcc"]);
    }

    // ---- bounce notices ----

    private static MimeMessage Notice(string body, string? failedHeader = null)
    {
        var text = new StringBuilder()
            .Append("From: Mail Delivery Subsystem <mailer-daemon@googlemail.com>\r\n")
            .Append("To: no-reply@speedcubingmadrid.org\r\n")
            .Append("Subject: Delivery Status Notification (Failure)\r\n")
            .Append("Date: Thu, 10 Dec 2026 18:00:00 +0000\r\n");
        if (failedHeader is not null)
        {
            text.Append("X-Failed-Recipients: ").Append(failedHeader).Append("\r\n");
        }

        text.Append("MIME-Version: 1.0\r\n").Append(body);
        return Load(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private const string Dsn =
        "Content-Type: multipart/report; report-type=delivery-status; boundary=\"b\"\r\n\r\n" +
        "--b\r\nContent-Type: text/plain\r\n\r\nNo se ha podido entregar.\r\n" +
        "--b\r\nContent-Type: message/delivery-status\r\n\r\n" +
        "Reporting-MTA: dns; googlemail.com\r\n\r\n" +
        "Final-Recipient: rfc822; Nadie@Example.org\r\nAction: failed\r\nStatus: 5.1.1\r\n\r\n" +
        "Final-Recipient: rfc822; lleno@example.org\r\nAction: failed\r\nStatus: 4.2.2\r\n\r\n" +
        "Final-Recipient: rfc822; lento@example.org\r\nAction: delayed\r\nStatus: 4.4.1\r\n\r\n" +
        "--b--\r\n";

    [Fact]
    public void A_delivery_status_report_gives_each_failed_recipient_with_its_status()
    {
        var bounces = BounceParser.Parse(Notice(Dsn));

        Assert.Equal(2, bounces.Count);
        Assert.Contains(new ParsedBounce("nadie@example.org", "5.1.1", true), bounces);
        Assert.Contains(new ParsedBounce("lleno@example.org", "4.2.2", false), bounces);
    }

    [Fact]
    public void Without_a_report_the_x_failed_recipients_header_is_used()
    {
        var bounces = BounceParser.Parse(Notice("Content-Type: text/plain\r\n\r\nNo se ha podido entregar.\r\n", "uno@example.org, <Dos@example.org>"));

        Assert.Equal(["dos@example.org", "uno@example.org"], bounces.Select(b => b.Recipient).Order(StringComparer.Ordinal).ToArray());
        Assert.All(bounces, b => Assert.True(b.Permanent));
    }

    [Fact]
    public void A_notice_without_recipients_gives_nothing()
    {
        Assert.Empty(BounceParser.Parse(Notice("Content-Type: text/plain\r\n\r\nHola\r\n", "not an address")));
    }
}
