using Ams.Api.IntegrationTests.Infrastructure;
using System.Net;
using System.Text.Json;
using Ams.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ams.Api.IntegrationTests.Admin;

[Collection(ApiTestGroup.Name)]
public class AdminPeopleTests(ApiFixture fixture)
{
    private static readonly string[] BirthDate = ["birthDate"];
    private static readonly string[] Nif = ["nif"];

    private static string Letters(int n = 10)
    {
        var chars = Guid.NewGuid().ToString("N").Select(c => (char)('a' + (c % 26))).Take(n).ToArray();
        chars[0] = char.ToUpperInvariant(chars[0]);
        return new string(chars);
    }

    private async Task<(ApiClient Admin, string Email, string LastName, Guid Id)> SeedAsync(string firstName = "Ana")
    {
        var host = AuthHost.Shared(fixture);
        var lastName = Letters();
        var email = await host.RegisteredEmailAsync(firstName, lastName);
        var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin);
        var response = await admin.GetAsync($"/api/admin/people?q={lastName}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var found = await ApiClient.JsonAsync(response);
        var id = found.GetProperty("items")[0].GetProperty("accountId").GetGuid();
        return (admin, email, lastName, id);
    }

    [Fact]
    public async Task Search_ignores_accents_and_case_and_matches_name_email_and_username()
    {
        var (admin, email, lastName, id) = await SeedAsync("José");
        using var _ = admin;

        foreach (var q in new[] { "Jose", "JOSÉ " + lastName.ToUpperInvariant(), lastName.ToLowerInvariant(), email, email[..12] })
        {
            var response = await admin.GetAsync("/api/admin/people?q=" + Uri.EscapeDataString(q));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await ApiClient.JsonAsync(response);
            Assert.Contains(json.GetProperty("items").EnumerateArray(), i => i.GetProperty("accountId").GetGuid() == id);
        }

        var item = (await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people?q={lastName}"))).GetProperty("items")[0];
        Assert.Equal("José", item.GetProperty("firstName").GetString());
        Assert.Equal(email, item.GetProperty("email").GetString());
        Assert.False(item.GetProperty("emailConfirmed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("wcaId").ValueKind);
        var username = item.GetProperty("username").GetString()!;
        var byUsername = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people?q={username}"));
        Assert.Contains(byUsername.GetProperty("items").EnumerateArray(), i => i.GetProperty("accountId").GetGuid() == id);
    }

    [Fact]
    public async Task Search_pages_results_and_treats_wildcards_literally()
    {
        var host = AuthHost.Shared(fixture);
        var last = Letters();
        for (var i = 0; i < 3; i++)
        {
            await host.RegisteredEmailAsync("Pau", last);
        }

        using var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin);
        var page = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people?q={last}&page=2&pageSize=2"));
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal(2, page.GetProperty("page").GetInt32());
        Assert.Equal(2, page.GetProperty("pageSize").GetInt32());
        Assert.Single(page.GetProperty("items").EnumerateArray());

        var capped = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/people?pageSize=1000"));
        Assert.Equal(100, capped.GetProperty("pageSize").GetInt32());

        var wildcard = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/people?q=%25%25_"));
        Assert.Equal(0, wildcard.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task File_has_identity_facts_without_birth_date_and_a_version()
    {
        var (admin, email, lastName, id) = await SeedAsync();
        using var _ = admin;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IIdentityApi>().SetBirthDateAsync(id, new DateOnly(2000, 3, 4));
        }

        var response = await admin.GetAsync($"/api/admin/people/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("2000-03-04", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("birthDate", raw, StringComparison.OrdinalIgnoreCase);
        var json = JsonDocument.Parse(raw).RootElement;
        Assert.Equal(lastName, json.GetProperty("lastName").GetString());
        Assert.Equal(email, json.GetProperty("email").GetString());
        Assert.False(json.GetProperty("isMinor").GetBoolean());
        Assert.True(json.GetProperty("age").GetInt32() >= 20);
        Assert.False(json.GetProperty("lockedOut").GetBoolean());
        Assert.Equal(0, json.GetProperty("sessionsActive").GetInt32());
        Assert.False(string.IsNullOrEmpty(json.GetProperty("version").GetString()));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/people/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Put_updates_names_and_wca_id_audits_and_rejects_a_stale_version()
    {
        var (admin, _, lastName, id) = await SeedAsync();
        using var _ = admin;
        var file = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}"));
        var version = file.GetProperty("version").GetString();
        var wca = "2015" + Letters(4).ToUpperInvariant() + "01";

        var ok = await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "María José", lastName, wcaId = wca.ToLowerInvariant(), version });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var updated = await ApiClient.JsonAsync(ok);
        Assert.Equal("María José", updated.GetProperty("firstName").GetString());
        Assert.Equal(wca, updated.GetProperty("wcaId").GetString());
        Assert.NotEqual(version, updated.GetProperty("version").GetString());

        // The old version is now stale.
        var stale = await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "Otra", lastName, wcaId = wca, version });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("concurrency_conflict", (await ApiClient.JsonAsync(stale)).GetProperty("code").GetString());

        var audit = await ScalarAsync(
            "SELECT actor_email || '|' || (data->>'fields') FROM audit.audit_log WHERE action = 'identity.person.updated' AND entity_id = @id",
            ("id", id.ToString()));
        Assert.NotNull(audit);
        Assert.Contains("@example.test|", audit, StringComparison.Ordinal);
        Assert.Contains("firstName", audit, StringComparison.Ordinal);
        Assert.Contains("wcaId", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(wca, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Put_validates_the_body_and_the_wca_id_is_unique()
    {
        var (admin, _, lastName, id) = await SeedAsync();
        var (other, _, otherLast, otherId) = await SeedAsync();
        using var a = admin;
        using var b = other;
        var version = (await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}"))).GetProperty("version").GetString();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "", lastName, version })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "Ana", lastName, wcaId = "nope", version })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "Ana", lastName })).StatusCode);

        var wca = "2016" + Letters(4).ToUpperInvariant() + "02";
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "Ana", lastName, wcaId = wca, version })).StatusCode);
        var otherVersion = (await ApiClient.JsonAsync(await other.GetAsync($"/api/admin/people/{otherId}"))).GetProperty("version").GetString();
        var clash = await other.PutAsync($"/api/admin/people/{otherId}", new { firstName = "Ana", lastName = otherLast, wcaId = wca, version = otherVersion });
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal("wca_id_taken", (await ApiClient.JsonAsync(clash)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ab ")]
    public async Task Reveal_requires_a_reason(string? reason)
    {
        var (admin, _, _, id) = await SeedAsync();
        using var _ = admin;
        var response = await admin.PostAsync($"/api/admin/people/{id}/reveal", new { fields = BirthDate, reason });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/api/admin/people/{id}/reveal", new { fields = Nif, reason = "motivo válido" })).StatusCode);
        Assert.Null(await ScalarAsync("SELECT 'x' FROM audit.audit_log WHERE action = 'sensitive.view' AND entity_id = @id LIMIT 1", ("id", id.ToString())));
    }

    [Fact]
    public async Task Reveal_returns_the_birth_date_and_writes_a_sensitive_access_audit_row_with_the_admin()
    {
        var (admin, _, _, id) = await SeedAsync();
        using var _ = admin;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IIdentityApi>().SetBirthDateAsync(id, new DateOnly(2001, 5, 6));
        }

        var response = await admin.PostAsync($"/api/admin/people/{id}/reveal", new { fields = BirthDate, reason = "Comprobar edad para la inscripción" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2001-05-06", (await ApiClient.JsonAsync(response)).GetProperty("birthDate").GetString());

        var row = await ScalarAsync(
            "SELECT entity || '|' || (data->>'reason') || '|' || coalesce(actor_email, '') || '|' || (data::text LIKE '%2001%')::text FROM audit.audit_log WHERE action = 'sensitive.view' AND entity_id = @id",
            ("id", id.ToString()));
        Assert.NotNull(row);
        var parts = row.Split('|');
        Assert.Equal("account", parts[0]);
        Assert.Equal("Comprobar edad para la inscripción", parts[1]);
        Assert.EndsWith("@example.test", parts[2], StringComparison.Ordinal);
        Assert.Equal("false", parts[3]);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/people/{Guid.NewGuid()}/reveal", new { fields = BirthDate, reason = "motivo válido" })).StatusCode);
    }

    [Fact]
    public async Task Identity_api_returns_people_summaries_with_age_and_skips_unknown_ids()
    {
        var (admin, email, lastName, id) = await SeedAsync();
        using var _ = admin;
        using var scope = fixture.Factory.Services.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IIdentityApi>();
        await api.SetBirthDateAsync(id, DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-10));

        var people = await api.GetPeopleAsync([id, Guid.NewGuid()]);
        var person = Assert.Single(people).Value;
        Assert.Equal(id, person.AccountId);
        Assert.Equal(lastName, person.LastName);
        Assert.Equal(email, person.Email);
        Assert.True(person.Age!.IsMinor);
        Assert.Empty(await api.GetPeopleAsync([]));
    }

    [Fact]
    public async Task Put_works_with_a_token_from_the_generic_csrf_endpoint_and_only_the_admin_cookie()
    {
        var (admin, _, lastName, id) = await SeedAsync();
        using var a = admin;
        await admin.RefreshCsrfAsync(); // GET /api/auth/csrf, as the panel does
        var version = (await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}"))).GetProperty("version").GetString();
        var ok = await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "Eva", lastName, version });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsync($"/api/admin/people/{id}", new { firstName = "Eva", lastName, version = "1" }, csrf: false)).StatusCode);
    }

    private async Task<string?> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (await command.ExecuteScalarAsync()) as string;
    }
}
