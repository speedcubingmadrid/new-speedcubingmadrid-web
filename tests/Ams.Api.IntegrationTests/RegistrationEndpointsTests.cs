using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ams.Api.IntegrationTests.Infrastructure;

namespace Ams.Api.IntegrationTests;

/// <summary>Combined registration <c>POST /api/membership/register</c> and <c>GET /api/membership/consent-texts</c>.</summary>
[Collection(ApiTestGroup.Name)]
public class RegistrationEndpointsTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Adult => Date(Today.AddYears(-30));

    private static string Teen => Date(Today.AddYears(-15));

    private static string Under14 => Date(Today.AddYears(-13).AddDays(-30));

    private static object Guardian => new { fullName = "Marta Gómez Ruiz", nif = "12345678Z", email = "marta@example.test", phone = "600123456" };

    private static object[] Consents(bool dataProcessing = true, bool telegram = false, string version = "v1") =>
    [
        new { type = "data_processing", granted = dataProcessing, textVersion = version },
        new { type = "telegram", granted = telegram, textVersion = version },
        new { type = "photos", granted = false, textVersion = version },
        new { type = "publish_data", granted = false, textVersion = version },
        new { type = "newsletter", granted = true, textVersion = version },
    ];

    private static async Task<object> Body(ApiClient client, string email, string birthDate, object? guardian = null, object[]? consents = null, string? altcha = null) => new
    {
        firstName = "Ana",
        lastName = "Pérez",
        email,
        password = AuthHost.Password,
        birthDate,
        nif = "12345678Z",
        guardian,
        consents = consents ?? Consents(),
        altcha = altcha ?? await client.SolveAltchaAsync(),
    };

    private static async Task<string> Normalised(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (JsonNode.Parse(text.Length == 0 ? "null" : text) is not JsonObject json)
        {
            return text;
        }

        json.Remove("traceId");
        json.Remove("correlationId");
        return json.ToJsonString();
    }

    private async Task<JsonElement> ProfileOf(string email)
    {
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        return await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
    }

    private async Task<JsonElement> ConsentsOf(string email)
    {
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        return await ApiClient.JsonAsync(await client.GetAsync("/api/me/consents"));
    }

    private static JsonElement Consent(JsonElement all, string type) => all.EnumerateArray().First(c => c.GetProperty("type").GetString() == type);

    [Fact]
    public async Task Consent_texts_are_public_and_cacheable()
    {
        using var client = Host.NewClient();
        var response = await client.GetAsync("/api/membership/consent-texts");
        var json = await ApiClient.JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("public", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal(5, json.GetArrayLength());
        Assert.Equal("data_processing", json[0].GetProperty("type").GetString());
        Assert.True(json[0].GetProperty("required").GetBoolean());
        Assert.False(json[1].GetProperty("required").GetBoolean());
        Assert.Equal("v1", json[0].GetProperty("textVersion").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json[0].GetProperty("text").GetString()));
    }

    [Fact]
    public async Task Created_adult_stores_birth_date_and_consents_and_has_a_complete_profile()
    {
        using var client = Host.NewClient();
        var email = AuthHost.NewEmail();

        var response = await client.PostAsync("/api/membership/register", await Body(client, email, Adult, guardian: Guardian));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var profile = await ProfileOf(email);
        Assert.Equal(Adult, profile.GetProperty("birthDate").GetString());
        Assert.True(profile.GetProperty("profileComplete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("guardian").ValueKind); // ignored for adults
        var consents = await ConsentsOf(email);
        Assert.True(Consent(consents, "data_processing").GetProperty("granted").GetBoolean());
        Assert.False(Consent(consents, "telegram").GetProperty("granted").GetBoolean());
        Assert.True(Consent(consents, "newsletter").GetProperty("granted").GetBoolean());
        Assert.False(Consent(consents, "data_processing").GetProperty("givenByGuardian").GetBoolean());
    }

    [Fact]
    public async Task Created_teen_stores_the_guardian()
    {
        using var client = Host.NewClient();
        var email = AuthHost.NewEmail();

        var response = await client.PostAsync("/api/membership/register", await Body(client, email, Teen, Guardian));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var profile = await ProfileOf(email);
        Assert.True(profile.GetProperty("isMinor").GetBoolean());
        Assert.True(profile.GetProperty("profileComplete").GetBoolean());
        Assert.Equal("Marta Gómez Ruiz", profile.GetProperty("guardian").GetProperty("fullName").GetString());
        Assert.False(Consent(await ConsentsOf(email), "data_processing").GetProperty("givenByGuardian").GetBoolean());
    }

    [Fact]
    public async Task Created_under_14_records_the_consents_as_given_by_the_guardian()
    {
        using var client = Host.NewClient();
        var email = AuthHost.NewEmail();

        var response = await client.PostAsync("/api/membership/register", await Body(client, email, Under14, Guardian));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True((await ProfileOf(email)).GetProperty("profileComplete").GetBoolean());
        Assert.True(Consent(await ConsentsOf(email), "data_processing").GetProperty("givenByGuardian").GetBoolean());
    }

    [Fact]
    public async Task Existing_email_writes_nothing_and_answers_like_a_new_account()
    {
        var existing = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();

        var fresh = await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), Adult));
        var duplicate = await client.PostAsync("/api/membership/register", await Body(client, existing, Teen, Guardian, Consents(telegram: true)));

        Assert.Equal(fresh.StatusCode, duplicate.StatusCode);
        Assert.Equal(await Normalised(fresh), await Normalised(duplicate));
        var profile = await ProfileOf(existing);
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("birthDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("guardian").ValueKind);
        Assert.False(profile.GetProperty("profileComplete").GetBoolean());
        Assert.All((await ConsentsOf(existing)).EnumerateArray(), c => Assert.Equal(JsonValueKind.Null, c.GetProperty("granted").ValueKind));
    }

    [Fact]
    public async Task Minor_without_guardian_is_rejected_and_creates_no_account()
    {
        using var client = Host.NewClient();
        var email = AuthHost.NewEmail();

        var response = await client.PostAsync("/api/membership/register", await Body(client, email, Teen));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");
        Assert.Equal("guardian_data_required", errors.GetProperty("guardian")[0].GetString());
        using var other = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.LoginAsync(email, AuthHost.Password)).StatusCode);
    }

    [Fact]
    public async Task Invalid_guardian_fields_use_prefixed_codes()
    {
        using var client = Host.NewClient();
        var guardian = new { fullName = "Marta", nif = "12345678A", email = "nope", phone = "" };

        var response = await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), Teen, guardian));

        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");
        Assert.Equal("guardian_name_incomplete", errors.GetProperty("guardian.fullName")[0].GetString());
        Assert.Equal("guardian_nif_invalid", errors.GetProperty("guardian.nif")[0].GetString());
        Assert.Equal("guardian_email_invalid", errors.GetProperty("guardian.email")[0].GetString());
    }

    [Fact]
    public async Task Missing_data_processing_and_stale_versions_are_rejected()
    {
        using var client = Host.NewClient();

        var missing = await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), Adult, consents: Consents(dataProcessing: false)));
        var stale = await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), Adult, consents: Consents(version: "v0")));
        var none = await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), Adult, consents: []));

        Assert.Equal("data_processing_required", (await ApiClient.JsonAsync(missing)).GetProperty("errors").GetProperty("consents")[0].GetString());
        Assert.Equal("text_version_stale", (await ApiClient.JsonAsync(stale)).GetProperty("errors").GetProperty("consents")[0].GetString());
        Assert.Equal("consents_required", (await ApiClient.JsonAsync(none)).GetProperty("errors").GetProperty("consents")[0].GetString());
    }

    [Fact]
    public async Task An_adult_cannot_register_without_a_nif()
    {
        using var client = Host.NewClient();
        var body = new { firstName = "Ana", lastName = "Pérez", email = AuthHost.NewEmail(), password = AuthHost.Password, birthDate = Adult, consents = Consents(), altcha = await client.SolveAltchaAsync() };

        var response = await client.PostAsync("/api/membership/register", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("nif_required", (await ApiClient.JsonAsync(response)).GetProperty("errors").GetProperty("nif")[0].GetString());
    }

    [Theory]
    [InlineData("", "birth_date_required")]
    [InlineData("not-a-date", "birth_date_invalid")]
    [InlineData("1850-01-01", "birth_date_too_old")]
    [InlineData("2999-01-01", "birth_date_future")]
    public async Task Bad_birth_dates_report_a_code(string birthDate, string code)
    {
        using var client = Host.NewClient();

        var response = await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), birthDate));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, (await ApiClient.JsonAsync(response)).GetProperty("errors").GetProperty("birthDate")[0].GetString());
    }

    [Fact]
    public async Task Identity_and_membership_errors_are_reported_together()
    {
        using var client = Host.NewClient();
        var body = new { firstName = "", lastName = "B", email = "nope", password = "short", birthDate = "", consents = Consents(false), altcha = await client.SolveAltchaAsync() };

        var response = await client.PostAsync("/api/membership/register", body);

        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");
        Assert.Equal("name_required", errors.GetProperty("firstName")[0].GetString());
        Assert.Equal("email_invalid", errors.GetProperty("email")[0].GetString());
        Assert.Equal("password_too_short", errors.GetProperty("password")[0].GetString());
        Assert.Equal("birth_date_required", errors.GetProperty("birthDate")[0].GetString());
        Assert.Equal("data_processing_required", errors.GetProperty("consents")[0].GetString());
    }

    [Fact]
    public async Task Altcha_is_required_and_single_use()
    {
        using var client = Host.NewClient();
        var solution = await client.SolveAltchaAsync();

        var missing = await client.PostAsync("/api/membership/register", new { firstName = "A", lastName = "B", email = AuthHost.NewEmail(), password = AuthHost.Password, birthDate = Adult, nif = "12345678Z", consents = Consents() });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("altcha_invalid", (await ApiClient.JsonAsync(missing)).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), Adult, altcha: solution))).StatusCode);
        var replay = await client.PostAsync("/api/membership/register", await Body(client, AuthHost.NewEmail(), Adult, altcha: solution));
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
    }

    [Fact]
    public async Task Is_rate_limited_like_the_auth_routes()
    {
        using var limited = new AuthHost(fixture, authIpPerMinute: 2);
        using var client = limited.NewClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await client.PostAsync("/api/membership/register", new { altcha = "x" })).StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }
}
