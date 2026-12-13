using System.Text;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Google;
using Ams.Messaging.Contracts;
using Ams.Messaging.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Ams.Api.IntegrationTests;

/// <summary>The hourly bounce reader against the real database and a simulated Gmail mailbox.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class BounceReaderTests(ApiFixture fixture)
{
    private sealed class FakeMailbox : IGmailClient
    {
        public Dictionary<string, string> Messages { get; } = [];

        public List<string> Downloaded { get; } = [];

        public List<string> Queries { get; } = [];

        public Task SendAsync(string sender, byte[] rawMessage, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<string>> ListMessageIdsAsync(string user, string query, int max, CancellationToken cancellationToken = default)
        {
            Queries.Add(user + " | " + query);
            return Task.FromResult<IReadOnlyList<string>>([.. Messages.Keys]);
        }

        public Task<byte[]> GetRawMessageAsync(string user, string messageId, CancellationToken cancellationToken = default)
        {
            Downloaded.Add(messageId);
            return Task.FromResult(Encoding.UTF8.GetBytes(Messages[messageId]));
        }
    }

    private static string Notice(string recipient, string status) =>
        "From: Mail Delivery Subsystem <mailer-daemon@googlemail.com>\r\nTo: no-reply@speedcubingmadrid.org\r\n" +
        "Subject: Delivery Status Notification (Failure)\r\nDate: Thu, 10 Dec 2026 18:00:00 +0000\r\nMIME-Version: 1.0\r\n" +
        "Content-Type: multipart/report; report-type=delivery-status; boundary=\"b\"\r\n\r\n" +
        "--b\r\nContent-Type: text/plain\r\n\r\nNo entregado.\r\n" +
        "--b\r\nContent-Type: message/delivery-status\r\n\r\nReporting-MTA: dns; googlemail.com\r\n\r\n" +
        $"Final-Recipient: rfc822; {recipient}\r\nAction: failed\r\nStatus: {status}\r\n\r\n--b--\r\n";

    private WebApplicationFactory<Program> Host(FakeMailbox mailbox, string transport) =>
        fixture.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Mail:Transport", transport);
            b.ConfigureServices(s =>
            {
                s.RemoveOutboxDispatcher();
                s.RemoveAll<IGmailClient>();
                s.AddSingleton<IGmailClient>(mailbox);
                // The transport is a singleton built from MailOptions at startup: rebuild it for this host's setting.
                s.RemoveAll<MailOptions>();
                s.AddSingleton(new MailOptions { Transport = transport });
            });
        });

    private static async Task<List<(string? Recipient, string? Status, bool Permanent)>> RowsAsync(WebApplicationFactory<Program> host, string gmailId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
        var rows = await db.EmailBounces.AsNoTracking().Where(b => b.GmailMessageId == gmailId).ToListAsync();
        return [.. rows.Select(r => (r.Recipient, r.Status, r.Permanent))];
    }

    private static async Task<int> RunAsync(WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IEmailBounceJob>().ReadBouncesAsync();
    }

    [Fact]
    public async Task Notices_are_read_once_and_the_failed_address_is_stored_encrypted()
    {
        var mailbox = new FakeMailbox();
        var id = "n" + Guid.NewGuid().ToString("N");
        var unreadable = "u" + Guid.NewGuid().ToString("N");
        mailbox.Messages[id] = Notice("Nadie@Example.org", "5.1.1");
        mailbox.Messages[unreadable] = "From: mailer-daemon@googlemail.com\r\nSubject: x\r\n\r\nsin informe\r\n";
        using var host = Host(mailbox, "Gmail");

        Assert.Equal(1, await RunAsync(host));
        Assert.Equal(0, await RunAsync(host)); // second run: nothing new, nothing downloaded again

        Assert.Equal(2, mailbox.Downloaded.Count);
        Assert.All(mailbox.Queries, q => Assert.Equal("no-reply@speedcubingmadrid.org | from:(mailer-daemon OR postmaster) newer_than:3d", q));
        Assert.Equal([("nadie@example.org", "5.1.1", true)], await RowsAsync(host, id));
        Assert.Equal([((string?)null, (string?)null, false)], await RowsAsync(host, unreadable));

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT recipient FROM messaging.email_bounces WHERE gmail_message_id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        var stored = (string)(await command.ExecuteScalarAsync())!;
        Assert.DoesNotContain("example.org", stored, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Nothing_is_read_unless_the_gmail_transport_is_active()
    {
        var mailbox = new FakeMailbox();
        mailbox.Messages["x" + Guid.NewGuid().ToString("N")] = Notice("a@example.org", "5.1.1");
        using var host = Host(mailbox, "File");

        Assert.Equal(0, await RunAsync(host));
        Assert.Empty(mailbox.Queries);
    }
}
