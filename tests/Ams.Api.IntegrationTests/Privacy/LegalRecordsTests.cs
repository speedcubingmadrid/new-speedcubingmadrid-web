using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>B12: the board reads and exports the encrypted legal records kept after an erasure.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class LegalRecordsTests(ApiFixture fixture)
{
    private PrivacyHost Host => PrivacyHost.Default(fixture);

    private async Task<(Guid Id, string Tag)> StoreAsync(DateTimeOffset keepUntil)
    {
        var tag = Guid.NewGuid().ToString("N")[..10];
        var id = await Host.WithScoped(sp => sp.GetRequiredService<ILegalRecordStore>().StoreAsync(
            "account", Guid.NewGuid().ToString(), "erased_account", new { person = new { lastName = "Legal" + tag, nif = "12345678Z" } }, keepUntil));
        return (id, tag);
    }

    [Fact]
    public async Task The_list_shows_no_content_and_hides_expired_records()
    {
        var (kept, tag) = await StoreAsync(DateTimeOffset.UtcNow.AddYears(1));
        var (expired, _) = await StoreAsync(DateTimeOffset.UtcNow.AddDays(-1));
        using var board = await Host.AdminAsync();

        var response = await board.GetAsync("/api/admin/legal-records");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains(kept.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(expired.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(tag, text, StringComparison.Ordinal);
        Assert.DoesNotContain("12345678Z", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reveal_needs_a_reason_and_a_recent_sign_in_and_is_audited()
    {
        var (id, tag) = await StoreAsync(DateTimeOffset.UtcNow.AddYears(1));
        var url = $"/api/admin/legal-records/{id}/reveal";

        using (var stale = await Host.AdminAsync(authMinutesAgo: 30))
        {
            var refused = await stale.PostAsync(url, new { reason = "Inspección" });
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(AdminAuth.ReauthRequiredCode, (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
        }

        using var board = await Host.AdminAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await board.PostAsync(url, new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await board.PostAsync($"/api/admin/legal-records/{Guid.NewGuid()}/reveal", new { reason = "Inspección" })).StatusCode);

        var response = await board.PostAsync(url, new { reason = "Requerimiento de Hacienda" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await ApiClient.JsonAsync(response);
        Assert.Equal("Legal" + tag, json.GetProperty("record").GetProperty("person").GetProperty("lastName").GetString());
        Assert.Equal("12345678Z", json.GetProperty("record").GetProperty("person").GetProperty("nif").GetString());
        Assert.Contains("Requerimiento de Hacienda", await Host.LastAuditDataAsync("sensitive.view", id.ToString()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_returns_every_kept_record_decrypted_and_is_audited()
    {
        var (id, tag) = await StoreAsync(DateTimeOffset.UtcNow.AddYears(1));
        using var board = await Host.AdminAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await board.PostAsync("/api/admin/legal-records/export", new { reason = "" })).StatusCode);
        var response = await board.PostAsync("/api/admin/legal-records/export", new { reason = "Auditoría anual de cuentas" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("registros-legales-", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        using var file = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Auditoría anual de cuentas", file.RootElement.GetProperty("reason").GetString());
        var record = file.RootElement.GetProperty("records").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == id);
        Assert.Equal("Legal" + tag, record.GetProperty("record").GetProperty("person").GetProperty("lastName").GetString());
        var audited = await Host.WithScoped(sp => sp.GetRequiredService<Ams.Audit.Infrastructure.AuditDbContext>().AuditLog
            .Where(a => a.Action == "legal_records.exported").OrderByDescending(a => a.Id).Select(a => a.Data).FirstAsync());
        Assert.Contains("Auditoría anual de cuentas", audited, StringComparison.Ordinal);
    }
}
