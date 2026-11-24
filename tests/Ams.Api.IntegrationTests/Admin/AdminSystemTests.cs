using Ams.Api.IntegrationTests.Infrastructure;
using System.Net;
using System.Text.Json;
using Ams.SharedKernel.Security;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>M4.8: <c>GET /api/admin/system</c> and the "Historial" endpoint of the member file.</summary>
[Collection(ApiTestGroup.Name)]
public class AdminSystemTests(ApiFixture fixture)
{
    private static readonly string[] BirthDate = ["birthDate"];

    private ApiClient NewClient() => AuthHost.Shared(fixture).NewClient();

    [Fact]
    public async Task System_is_for_the_board_only()
    {
        using var anonymous = NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/system")).StatusCode);

        using var editor = NewClient();
        await AdminTestAuth.SignInAsync(editor, AdminAuth.RoleContentEditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/admin/system")).StatusCode);
    }

    [Fact]
    public async Task System_lists_the_latest_audit_rows_without_data_and_reports_no_backup_when_unconfigured()
    {
        using var admin = NewClient();
        await AdminTestAuth.SignInAsync(admin);

        // An audited admin action: reveal on the admin's own linked account.
        var target = await AuthHost.Shared(fixture).RegisteredEmailAsync();
        using var own = NewClient();
        await AdminTestAuth.SignInAsync(own, email: target);
        var accountId = (await ApiClient.JsonAsync(await own.GetAsync("/api/admin/me"))).GetProperty("accountId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await own.PostAsync($"/api/admin/people/{accountId}/reveal", new { fields = BirthDate, reason = "motivo de prueba" })).StatusCode);

        var response = await admin.GetAsync("/api/admin/system");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var json = await ApiClient.JsonAsync(response);

        Assert.Equal(JsonValueKind.Null, json.GetProperty("backupLastSuccess").ValueKind);
        Assert.False(json.GetProperty("backupConfigured").GetBoolean());
        var rows = json.GetProperty("audit").EnumerateArray().ToList();
        Assert.InRange(rows.Count, 1, 100);
        Assert.All(rows, r =>
        {
            Assert.True(r.TryGetProperty("action", out _));
            Assert.True(r.TryGetProperty("entity", out _));
            Assert.True(r.TryGetProperty("occurredAt", out _));
            Assert.Equal(JsonValueKind.Null, r.GetProperty("data").ValueKind);
            Assert.False(r.TryGetProperty("ipAddress", out _));
        });
        Assert.Contains(rows, r => r.GetProperty("action").GetString() == "sensitive.view"
            && r.GetProperty("entityId").GetString() == accountId.ToString()
            && r.GetProperty("actorEmail").GetString() == target);
    }

    [Fact]
    public async Task System_shows_the_backup_heartbeat_and_the_recurring_jobs()
    {
        var heartbeat = Path.Combine(Path.GetTempPath(), $"ams-heartbeat-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(heartbeat, "2026-11-19T03:00:12Z\n");
        try
        {
            using var factory = fixture.Factory.WithWebHostBuilder(b =>
            {
                b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Backup:HeartbeatFile"] = heartbeat }));
                b.ConfigureServices(s =>
                {
                    s.RemoveOutboxDispatcher();
                    // Hangfire is off for the fixture: give this host storage only (no servers) in its own schema.
                    s.AddHangfire(c => c.UsePostgreSqlStorage(
                        o => o.UseNpgsqlConnection(fixture.ConnectionString),
                        new PostgreSqlStorageOptions { SchemaName = "hangfire_systemtest" }));
                });
            });
            using var admin = new ApiClient(factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false }));
            await AdminTestAuth.SignInAsync(admin);
            factory.Services.GetRequiredService<IRecurringJobManager>()
                .AddOrUpdate("system-test-job", () => Console.WriteLine("x"), "0 4 * * *", new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });

            var json = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/system"));
            Assert.True(json.GetProperty("backupConfigured").GetBoolean());
            Assert.Equal(DateTimeOffset.Parse("2026-11-19T03:00:12Z", System.Globalization.CultureInfo.InvariantCulture), json.GetProperty("backupLastSuccess").GetDateTimeOffset());
            Assert.True(json.GetProperty("hangfireEnabled").GetBoolean());
            var job = json.GetProperty("jobs").EnumerateArray().Single(j => j.GetProperty("id").GetString() == "system-test-job");
            Assert.Equal("0 4 * * *", job.GetProperty("cron").GetString());
            Assert.NotEqual(JsonValueKind.Null, job.GetProperty("nextExecution").ValueKind);
            Assert.Equal(JsonValueKind.Null, job.GetProperty("lastExecution").ValueKind);
        }
        finally
        {
            File.Delete(heartbeat);
        }
    }

    [Fact]
    public async Task History_returns_the_audit_and_sensitive_access_rows_of_the_account_paged()
    {
        var host = AuthHost.Shared(fixture);
        var email = await host.RegisteredEmailAsync();
        using var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin, email: email);
        var id = (await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/me"))).GetProperty("accountId").GetGuid();

        var version = (await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}"))).GetProperty("version").GetString();
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "Marta", lastName = "Pérez", version })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/people/{id}/reveal", new { fields = BirthDate, reason = "ver edad" })).StatusCode);

        var page1 = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}/history?page=1&pageSize=1"));
        Assert.Equal(1, page1.GetProperty("items").GetArrayLength());
        Assert.True(page1.GetProperty("total").GetInt32() >= 2);
        var first = page1.GetProperty("items")[0];
        Assert.Equal("sensitive.view", first.GetProperty("action").GetString()); // newest first
        Assert.Equal(email, first.GetProperty("actorEmail").GetString());
        Assert.Equal("ver edad", first.GetProperty("data").GetProperty("reason").GetString());

        var page2 = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}/history?page=2&pageSize=1"));
        Assert.Equal("identity.person.updated", page2.GetProperty("items")[0].GetProperty("action").GetString());

        using var editor = host.NewClient();
        await AdminTestAuth.SignInAsync(editor, AdminAuth.RoleContentEditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync($"/api/admin/people/{id}/history")).StatusCode);
    }
}
