using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Messaging.Application;
using Ams.Messaging.Contracts;
using Ams.Messaging.Domain;
using Ams.Messaging.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Ams.Api.IntegrationTests;

/// <summary>
/// M2.10: the persistent e-mail queue. Hangfire is disabled in the test host, so <see cref="IEmailService.EnqueueAsync"/>
/// uses the inline dispatcher: the mail is rendered and sent (single attempt) before it returns.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class EmailQueueTests(ApiFixture fixture) : IDisposable
{
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    private sealed class SwitchableTransport : IEmailTransport
    {
        private readonly List<EmailMessage> _sent = [];

        public bool Fail { get; set; }

        public IReadOnlyList<EmailMessage> Sent
        {
            get
            {
                lock (_sent)
                {
                    return [.. _sent];
                }
            }
        }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("smtp down for " + message.To[0]);
            }

            lock (_sent)
            {
                _sent.Add(message);
            }

            return Task.CompletedTask;
        }
    }

    private (IServiceProvider Services, SwitchableTransport Transport) NewHost()
    {
        var transport = new SwitchableTransport();
        var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveOutboxDispatcher();
            services.RemoveAll<IEmailTransport>();
            services.AddSingleton<IEmailTransport>(transport);
        }));
        _disposables.Add(factory);
        return (factory.Services, transport);
    }

    private static TemplatedEmail Reset(string to, Guid accountId, string? key = null) => new(
        "identity/reset-password",
        [to],
        "Restablece tu contraseña de AMS",
        new Dictionary<string, object?> { ["name"] = "Ana", ["link"] = "https://localhost/restablecer?token=t0k3n" },
        accountId,
        "security",
        ReplyTo: "junta@example.test",
        DeduplicationKey: key);

    private async Task<string[]> RawRowAsync(Guid accountId)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT status, recipients, model_json, subject, last_error, attempts::text, coalesce(sent_at::text, '') FROM messaging.email_log WHERE account_id = @a",
            connection);
        command.Parameters.AddWithValue("a", accountId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "No email_log row for the account");
        return [.. Enumerable.Range(0, 7).Select(i => reader.IsDBNull(i) ? string.Empty : reader.GetString(i))];
    }

    [Fact]
    public async Task A_queued_mail_is_rendered_and_sent_and_the_log_keeps_no_content_afterwards()
    {
        var (services, transport) = NewHost();
        var account = Guid.NewGuid();
        var to = AuthHost.NewEmail();

        await using (var scope = services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<IEmailService>().EnqueueAsync(Reset(to, account)));
        }

        var mail = Assert.Single(transport.Sent);
        Assert.Equal([to], mail.To);
        Assert.Equal("Restablece tu contraseña de AMS", mail.Subject);
        Assert.Equal("junta@example.test", mail.ReplyTo);
        Assert.Contains("https://localhost/restablecer?token=t0k3n", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("Hola Ana,", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("<html", mail.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Restablecer contraseña", mail.HtmlBody, StringComparison.Ordinal);

        var row = await RawRowAsync(account);
        Assert.Equal("sent", row[0]);
        Assert.DoesNotContain(to, row[1], StringComparison.Ordinal); // recipients are encrypted at rest
        Assert.Equal("1", row[5]);
        Assert.NotEqual(string.Empty, row[6]);
        await using (var scope = services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<MessagingDbContext>().EmailLog.AsNoTracking().SingleAsync(e => e.AccountId == account);
            Assert.Equal(string.Empty, stored.Subject); // content is dropped once delivered
            Assert.Equal("{}", stored.ModelJson);
            Assert.Null(stored.ReplyTo);
        }
    }

    [Fact]
    public async Task Content_is_encrypted_at_rest_in_a_failed_row()
    {
        var (services, transport) = NewHost();
        transport.Fail = true;
        var account = Guid.NewGuid();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IEmailService>().EnqueueAsync(Reset(AuthHost.NewEmail(), account));
        }

        var row = await RawRowAsync(account);
        Assert.Equal("failed", row[0]);
        Assert.DoesNotContain("t0k3n", row[2], StringComparison.Ordinal);
        Assert.DoesNotContain("Ana", row[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_deduplication_key_queues_only_one_mail()
    {
        var (services, transport) = NewHost();
        var account = Guid.NewGuid();
        var to = AuthHost.NewEmail();
        var key = "test:" + Guid.NewGuid().ToString("N");

        await using (var scope = services.CreateAsyncScope())
        {
            var emails = scope.ServiceProvider.GetRequiredService<IEmailService>();
            Assert.True(await emails.EnqueueAsync(Reset(to, account, key)));
            Assert.False(await emails.EnqueueAsync(Reset(to, Guid.NewGuid(), key)));
        }

        await using (var scope = services.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<IEmailService>().EnqueueAsync(Reset(to, Guid.NewGuid(), key)));
        }

        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task A_transport_failure_never_breaks_the_caller_and_is_recorded_by_type_only()
    {
        var (services, transport) = NewHost();
        transport.Fail = true;
        var account = Guid.NewGuid();
        var to = AuthHost.NewEmail();

        await using (var scope = services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<IEmailService>().EnqueueAsync(Reset(to, account)));
        }

        var row = await RawRowAsync(account);
        Assert.Equal("failed", row[0]);
        Assert.Equal("InvalidOperationException", row[4]);
        Assert.DoesNotContain(to, row[4], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_template_fails_the_mail_without_sending()
    {
        var (services, transport) = NewHost();
        var account = Guid.NewGuid();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IEmailService>().EnqueueAsync(
                new TemplatedEmail("nope/missing", [AuthHost.NewEmail()], "s", new Dictionary<string, object?>(), account));
        }

        var row = await RawRowAsync(account);
        Assert.Equal("failed", row[0]);
        Assert.Equal("TemplateNotFoundException", row[4]);
        Assert.Empty(transport.Sent);
    }

    [Fact]
    public async Task The_hangfire_job_retries_transport_errors_and_stops_after_five_attempts()
    {
        var (services, transport) = NewHost();
        transport.Fail = true;
        var account = Guid.NewGuid();
        Guid id;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
            var row = new EmailLog
            {
                Id = Guid.CreateVersion7(),
                Template = "identity/reset-password",
                Category = "security",
                AccountId = account,
                Recipients = "[\"a@example.test\"]",
                Subject = "Asunto",
                ModelJson = "{\"name\":\"Ana\",\"link\":\"https://localhost/x\"}",
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.EmailLog.Add(row);
            await db.SaveChangesAsync();
            id = row.Id;
        }

        async Task RunAsync()
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SendEmailJob>().RunAsync(id, CancellationToken.None);
        }

        for (var attempt = 1; attempt < SendEmailJob.MaxAttempts; attempt++)
        {
            await Assert.ThrowsAsync<EmailSendFailedException>(RunAsync);
            Assert.Equal("queued", (await RawRowAsync(account))[0]);
            Assert.Equal(attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), (await RawRowAsync(account))[5]);
        }

        await RunAsync(); // fifth attempt: gives up without throwing (Hangfire would otherwise retry again)
        Assert.Equal("failed", (await RawRowAsync(account))[0]);

        await RunAsync(); // a closed row is never touched again
        Assert.Equal(SendEmailJob.MaxAttempts.ToString(System.Globalization.CultureInfo.InvariantCulture), (await RawRowAsync(account))[5]);
        Assert.Empty(transport.Sent);
    }

    [Fact]
    public async Task The_hangfire_job_sends_after_a_transient_failure()
    {
        var (services, transport) = NewHost();
        var account = Guid.NewGuid();
        transport.Fail = true;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
            db.EmailLog.Add(new EmailLog
            {
                Id = Guid.CreateVersion7(),
                Template = "identity/password-changed",
                Category = "security",
                AccountId = account,
                Recipients = "[\"b@example.test\"]",
                Subject = "Tu contraseña de AMS ha cambiado",
                ModelJson = "{\"name\":null,\"reset_link\":\"https://localhost/r\",\"close_sessions_link\":\"https://localhost/c?token=t\"}",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        Guid id;
        await using (var scope = services.CreateAsyncScope())
        {
            id = await scope.ServiceProvider.GetRequiredService<MessagingDbContext>().EmailLog.Where(e => e.AccountId == account).Select(e => e.Id).SingleAsync();
        }

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<EmailSendFailedException>(() => scope.ServiceProvider.GetRequiredService<SendEmailJob>().RunAsync(id, CancellationToken.None));
        }

        transport.Fail = false;
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SendEmailJob>().RunAsync(id, CancellationToken.None);
        }

        Assert.Equal("sent", (await RawRowAsync(account))[0]);
        Assert.Equal("Tu contraseña de AMS ha cambiado", Assert.Single(transport.Sent).Subject);
    }

    private static async Task<Guid> InsertQueuedAsync(IServiceProvider services, Guid account, TimeSpan age, int attempts = 0, string status = EmailStatus.Queued)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
        var row = new EmailLog
        {
            Id = Guid.CreateVersion7(),
            Template = "identity/password-changed",
            Category = "security",
            AccountId = account,
            Recipients = "[\"sweep@example.test\"]",
            Subject = "Tu contraseña de AMS ha cambiado",
            ModelJson = "{\"name\":null,\"reset_link\":\"https://localhost/r\",\"close_sessions_link\":\"https://localhost/c?token=t\"}",
            Status = status,
            Attempts = attempts,
            CreatedAt = DateTimeOffset.UtcNow - age,
        };
        db.EmailLog.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private static async Task<int> SweepAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessagingJobs>().SweepQueuedAsync();
    }

    [Fact]
    public async Task The_sweeper_sends_a_row_stuck_in_the_queue_exactly_once()
    {
        var (services, transport) = NewHost();
        var account = Guid.NewGuid();
        await InsertQueuedAsync(services, account, TimeSpan.FromMinutes(30));

        Assert.True(await SweepAsync(services) >= 1);
        Assert.Equal("sent", (await RawRowAsync(account))[0]);
        Assert.Single(transport.Sent);

        await SweepAsync(services); // a second sweep finds nothing to do for this row
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task The_sweeper_leaves_recent_sent_failed_and_retrying_rows_alone()
    {
        var (services, transport) = NewHost();
        var recent = Guid.NewGuid();
        var sent = Guid.NewGuid();
        var failed = Guid.NewGuid();
        var retrying = Guid.NewGuid();
        await InsertQueuedAsync(services, recent, TimeSpan.FromMinutes(2));
        await InsertQueuedAsync(services, sent, TimeSpan.FromHours(1), status: EmailStatus.Sent);
        await InsertQueuedAsync(services, failed, TimeSpan.FromHours(1), status: EmailStatus.Failed);
        await InsertQueuedAsync(services, retrying, TimeSpan.FromMinutes(45), attempts: 2); // a Hangfire retry is still scheduled

        await SweepAsync(services);

        Assert.Equal(["queued", "sent", "failed", "queued"], [(await RawRowAsync(recent))[0], (await RawRowAsync(sent))[0], (await RawRowAsync(failed))[0], (await RawRowAsync(retrying))[0]]);
        Assert.Empty(transport.Sent);
    }

    [Fact]
    public async Task A_retrying_row_whose_retries_are_over_is_swept()
    {
        var (services, transport) = NewHost();
        var account = Guid.NewGuid();
        await InsertQueuedAsync(services, account, TimeSpan.FromHours(3), attempts: 2);

        await SweepAsync(services);

        Assert.Equal("sent", (await RawRowAsync(account))[0]);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task Concurrent_dispatches_of_the_same_row_send_one_mail()
    {
        var (services, transport) = NewHost();
        var account = Guid.NewGuid();
        var id = await InsertQueuedAsync(services, account, TimeSpan.FromMinutes(30));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SendEmailJob>().RunAsync(id, CancellationToken.None);
        }));

        Assert.Single(transport.Sent);
        var row = await RawRowAsync(account);
        Assert.Equal(("sent", "1"), (row[0], row[5]));
    }

    [Fact]
    public async Task Registration_queues_the_confirmation_mail_through_the_log()
    {
        var host = AuthHost.Shared(fixture);
        var email = AuthHost.NewEmail();
        using var client = host.NewClient();

        var response = await client.PostAsync(
            "/api/auth/register",
            new { firstName = "Ana", lastName = "García", email, password = AuthHost.Password, altcha = await client.SolveAltchaAsync() },
            csrf: false);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var mail = Assert.Single(await host.Mail.WaitAsync(email));
        Assert.Equal("Confirma tu correo en AMS", mail.Subject);
        Assert.NotNull(mail.HtmlBody);
        Assert.Contains("Confirmar correo", mail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Hola Ana,", mail.TextBody, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(CapturingEmailTransport.TokenFrom(mail)));
    }
}
