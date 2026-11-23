using Ams.Messaging.Contracts;
using Ams.Messaging.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ams.Api.IntegrationTests;

public class EmailTransportTests
{
    private sealed class Capture : IEmailTransport
    {
        public List<EmailMessage> Sent { get; } = [];

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private static AllowListEmailTransport Create(Capture inner) =>
        new(inner, "board@example.org, @speedcubingmadrid.org", NullLogger<AllowListEmailTransport>.Instance);

    [Fact]
    public async Task Allowed_addresses_and_domains_receive_mail_others_are_dropped()
    {
        var inner = new Capture();
        await Create(inner).SendAsync(new EmailMessage(
            ["Board@Example.org", "someone@speedcubingmadrid.org", "member@gmail.com"], "Hi", "body"));

        var sent = Assert.Single(inner.Sent);
        Assert.Equal(["Board@Example.org", "someone@speedcubingmadrid.org"], sent.To);
    }

    [Fact]
    public async Task Nothing_is_sent_when_no_recipient_is_allowed()
    {
        var inner = new Capture();
        await Create(inner).SendAsync(new EmailMessage(["member@gmail.com"], "Hi", "body"));
        Assert.Empty(inner.Sent);
    }

    [Fact]
    public async Task File_transport_writes_the_message()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ams-mail-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var transport = new FileEmailTransport(new MailOptions { FileDirectory = dir }, TimeProvider.System);
            await transport.SendAsync(new EmailMessage(["a@b.c"], "Asunto", "Cuerpo"));

            var file = Assert.Single(Directory.GetFiles(dir));
            var content = await File.ReadAllTextAsync(file);
            Assert.Contains("Subject: Asunto", content, StringComparison.Ordinal);
            Assert.Contains("To: a@b.c", content, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task File_transport_writes_the_reply_to_header_only_when_present()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ams-mail-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var transport = new FileEmailTransport(new MailOptions { FileDirectory = dir }, TimeProvider.System);
            await transport.SendAsync(new EmailMessage(["a@b.c"], "Con", "Cuerpo", ReplyTo: "persona@example.test"));
            await transport.SendAsync(new EmailMessage(["a@b.c"], "Sin", "Cuerpo"));

            var contents = (await Task.WhenAll(Directory.GetFiles(dir).Select(f => File.ReadAllTextAsync(f)))).ToList();
            Assert.Single(contents, c => c.Contains("Reply-To: persona@example.test", StringComparison.Ordinal));
            Assert.Single(contents, c => !c.Contains("Reply-To:", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
