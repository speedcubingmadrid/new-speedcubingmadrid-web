using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Audit.Alerts;
using Ams.Audit.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Api.IntegrationTests;

/// <summary>Security alert digest and monthly review (Audit module): content, dedup, quiet period, retries, no sensitive values.</summary>
[Collection(ApiTestGroup.Name)]
public class SecurityAlertTests(ApiFixture fixture)
{
    private sealed class RecordingTransport : IEmailTransport
    {
        public List<EmailMessage> Sent { get; } = [];

        public bool Fail { get; set; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("smtp down");
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeActor(string? email) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid? AccountId => null;

        public Guid? ActingAsId => null;

        public IReadOnlyCollection<string> Roles => [];

        public string? IpAddress => "203.0.113.77";

        public string? UserAgent => "test-agent";

        public string? ActorEmail => email;
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly AsyncServiceScope _scope;

        public Harness(ApiFixture fixture, SecurityAlertOptions options, FakeTimeProvider? time = null)
        {
            _scope = fixture.Factory.Services.CreateAsyncScope();
            Db = _scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            Time = time ?? new FakeTimeProvider(DateTimeOffset.UtcNow);
            Transport = new RecordingTransport();
            Service = new SecurityAlertService(Db, Transport, Options.Create(options), Time, NullLogger<SecurityAlertService>.Instance);
        }

        public AuditDbContext Db { get; }

        public FakeTimeProvider Time { get; }

        public RecordingTransport Transport { get; }

        public SecurityAlertService Service { get; }

        /// <summary>Starts the job's cursor at the newest row, so rows written by other tests are history.</summary>
        public async Task ResetCursorAsync()
        {
            var latest = await Db.AuditLog.MaxAsync(e => (long?)e.Id) ?? 0;
            var cursor = await Db.AlertStates.SingleOrDefaultAsync(s => s.Key == "cursor");
            if (cursor is null)
            {
                Db.AlertStates.Add(new AlertState { Key = "cursor", LongValue = latest });
            }
            else
            {
                cursor.LongValue = latest;
            }

            var last = await Db.AlertStates.SingleOrDefaultAsync(s => s.Key == "last_digest");
            if (last is not null)
            {
                Db.AlertStates.Remove(last);
            }

            await Db.SaveChangesAsync();
        }

        public Task RecordAsync(string action, string entity, string? entityId, object? data = null, string? actor = "ana@example.org") =>
            new AuditLog(Db, new FakeActor(actor), Time).RecordAsync(action, entity, entityId, data);

        public ValueTask DisposeAsync() => _scope.DisposeAsync();
    }

    private static readonly string[] BoardRole = ["board"];
    private static readonly string[] PhoneField = ["phone"];

    private static SecurityAlertOptions Options5() => new() { AlertEmail = "board@example.org", FailedLoginThreshold = 5, QuietPeriod = TimeSpan.FromMinutes(30) };

    [Fact]
    public async Task Digest_lists_the_events_and_contains_no_sensitive_values()
    {
        await using var h = new Harness(fixture, Options5());
        await h.ResetCursorAsync();

        for (var i = 0; i < 6; i++)
        {
            await h.RecordAsync(SecurityAuditActions.LoginFailed, "account", null, actor: null);
        }

        await h.RecordAsync(SecurityAuditActions.LockedOut, "account", "11111111-1111-1111-1111-111111111111", actor: null);
        await h.RecordAsync(SecurityAuditActions.AdminLogin, "account", "22222222-2222-2222-2222-222222222222", new { firstLogin = true }, "newadmin@example.org");
        await h.RecordAsync(SecurityAuditActions.RolesChanged, "account", "33333333-3333-3333-3333-333333333333", new { added = BoardRole, removed = Array.Empty<string>() }, "boss@example.org");
        await h.RecordAsync(SecurityAuditActions.SensitiveView, "member", "44444444-4444-4444-4444-444444444444", new { reason = "pidió su NIF 12345678Z por teléfono" }, "ana@example.org");
        await h.RecordAsync(SecurityAuditActions.MembersExported, "member_export", null, new { includeSensitive = true, rows = 42, reason = "secreto-motivo" }, "ana@example.org");
        await h.RecordAsync(SecurityAuditActions.MembersExported, "member_export", null, new { includeSensitive = false, rows = 99 }, "ana@example.org");
        await h.RecordAsync(SecurityAuditActions.WebhookRejected, "webhook", "stripe", actor: null);
        await h.RecordAsync("member.profile_updated", "member", "5", new { fields = PhoneField });

        Assert.True(await h.Service.RunAsync());

        var mail = Assert.Single(h.Transport.Sent);
        Assert.Equal(["board@example.org"], mail.To);
        var body = mail.TextBody;
        Assert.Contains("6 intentos fallidos", body, StringComparison.Ordinal);
        Assert.Contains("1 bloqueo", body, StringComparison.Ordinal);
        Assert.Contains("newadmin@example.org entró en el panel (primer acceso)", body, StringComparison.Ordinal);
        Assert.Contains("boss@example.org cambió los roles de la cuenta 33333333-3333-3333-3333-333333333333: +board", body, StringComparison.Ordinal);
        Assert.Contains("ana@example.org consultó datos sensibles (member 44444444-4444-4444-4444-444444444444)", body, StringComparison.Ordinal);
        Assert.Contains("exportó 42 filas con columnas sensibles", body, StringComparison.Ordinal);
        Assert.DoesNotContain("99 filas", body, StringComparison.Ordinal);
        Assert.Contains("Webhooks rechazados", body, StringComparison.Ordinal);

        // No free text, NIFs, IPs or user agents.
        Assert.DoesNotContain("12345678Z", body, StringComparison.Ordinal);
        Assert.DoesNotContain("pidió", body, StringComparison.Ordinal);
        Assert.DoesNotContain("secreto-motivo", body, StringComparison.Ordinal);
        Assert.DoesNotContain("203.0.113.77", body, StringComparison.Ordinal);
        Assert.DoesNotContain("test-agent", body, StringComparison.Ordinal);
        Assert.DoesNotContain("profile_updated", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rows_are_reported_once_and_bursts_wait_for_the_quiet_period()
    {
        await using var h = new Harness(fixture, Options5());
        await h.ResetCursorAsync();

        await h.RecordAsync(SecurityAuditActions.LockedOut, "account", "aaaaaaaa-0000-0000-0000-000000000001", actor: null);
        Assert.True(await h.Service.RunAsync());
        Assert.False(await h.Service.RunAsync()); // nothing new: dedup by cursor
        Assert.Single(h.Transport.Sent);

        // A new event inside the quiet period is held back...
        h.Time.Advance(TimeSpan.FromMinutes(10));
        await h.RecordAsync(SecurityAuditActions.AdminLogin, "account", "bbbbbbbb-0000-0000-0000-000000000002", new { firstLogin = false }, "late@example.org");
        Assert.False(await h.Service.RunAsync());
        Assert.Single(h.Transport.Sent);

        // ...and goes out once, in the next digest, without repeating the first one.
        h.Time.Advance(TimeSpan.FromMinutes(25));
        Assert.True(await h.Service.RunAsync());
        Assert.Equal(2, h.Transport.Sent.Count);
        var second = h.Transport.Sent[1].TextBody;
        Assert.Contains("late@example.org", second, StringComparison.Ordinal);
        Assert.DoesNotContain("bloqueo", second, StringComparison.Ordinal);
        Assert.False(await h.Service.RunAsync());
    }

    [Fact]
    public async Task A_few_failed_logins_are_not_a_spike()
    {
        await using var h = new Harness(fixture, Options5());
        await h.ResetCursorAsync();

        for (var i = 0; i < 4; i++)
        {
            await h.RecordAsync(SecurityAuditActions.LoginFailed, "account", null, actor: null);
        }

        Assert.False(await h.Service.RunAsync());
        Assert.Empty(h.Transport.Sent);

        // Consumed: they do not add up with later ones to a "spike" over a long time.
        await h.RecordAsync(SecurityAuditActions.LoginFailed, "account", null, actor: null);
        Assert.False(await h.Service.RunAsync());
        Assert.Empty(h.Transport.Sent);
    }

    [Fact]
    public async Task A_failed_mail_keeps_the_rows_for_the_next_run()
    {
        await using var h = new Harness(fixture, Options5());
        await h.ResetCursorAsync();
        await h.RecordAsync(SecurityAuditActions.LockedOut, "account", "cccccccc-0000-0000-0000-000000000003", actor: null);

        h.Transport.Fail = true;
        Assert.False(await h.Service.RunAsync());
        Assert.Empty(h.Transport.Sent);

        h.Transport.Fail = false;
        Assert.True(await h.Service.RunAsync());
        Assert.Single(h.Transport.Sent);
    }

    [Fact]
    public async Task Without_a_recipient_nothing_is_sent_and_nothing_breaks()
    {
        await using var h = new Harness(fixture, new SecurityAlertOptions { AlertEmail = string.Empty });
        await h.ResetCursorAsync();
        await h.RecordAsync(SecurityAuditActions.LockedOut, "account", "dddddddd-0000-0000-0000-000000000004", actor: null);

        Assert.False(await h.Service.RunAsync());
        Assert.Empty(h.Transport.Sent);
        Assert.False(await h.Service.RunAsync());
    }

    [Fact]
    public async Task Monthly_review_counts_actions_per_admin_once_per_month()
    {
        // A month long ago, so that the future-proof clock of other tests never meets these rows.
        var seedTime = new FakeTimeProvider(new DateTimeOffset(2020, 5, 10, 12, 0, 0, TimeSpan.Zero));
        await using (var seeder = new Harness(fixture, Options5(), seedTime))
        {
            await seeder.RecordAsync(SecurityAuditActions.SensitiveView, "member", "1", new { reason = "x" }, "ana@example.org");
            await seeder.RecordAsync(SecurityAuditActions.SensitiveView, "member", "2", new { reason = "y" }, "ana@example.org");
            await seeder.RecordAsync(SecurityAuditActions.MembersExported, "member_export", null, new { includeSensitive = true, rows = 3 }, "ana@example.org");
            await seeder.RecordAsync(SecurityAuditActions.RolesChanged, "account", "9", new { added = BoardRole }, "boss@example.org");
            await seeder.RecordAsync("member.profile_updated", "member", "7", new { fields = PhoneField }, "boss@example.org");
        }

        var reviewTime = new FakeTimeProvider(new DateTimeOffset(2020, 6, 1, 6, 30, 0, TimeSpan.Zero)); // 08:30 in Madrid
        await using var h = new Harness(fixture, Options5(), reviewTime);

        Assert.True(await h.Service.SendMonthlyReviewAsync());
        var mail = Assert.Single(h.Transport.Sent);
        Assert.Contains("2020-05", mail.Subject, StringComparison.Ordinal);
        Assert.Contains("ana@example.org: 2 consulta(s) sensible(s), 1 exportación(es) con columnas sensibles, 0 cambio(s) de roles, 3 acción(es) en total.", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("boss@example.org: 0 consulta(s) sensible(s), 0 exportación(es) con columnas sensibles, 1 cambio(s) de roles, 2 acción(es) en total.", mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("203.0.113.77", mail.TextBody, StringComparison.Ordinal);

        Assert.False(await h.Service.SendMonthlyReviewAsync()); // already sent for that month
        Assert.Single(h.Transport.Sent);
    }
}
