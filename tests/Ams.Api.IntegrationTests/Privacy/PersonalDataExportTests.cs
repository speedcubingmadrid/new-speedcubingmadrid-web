using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>M5 "Mis datos": <c>GET /api/me/export</c> (JSON and PDF) holds everything about the caller and nothing about anybody else.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class PersonalDataExportTests(ApiFixture fixture)
{
    private const string Dni = "12345678Z";

    private PrivacyHost Host => PrivacyHost.Default(fixture);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Token() => new([.. Guid.NewGuid().ToString("N")[..8].Select(c => (char)(c is >= (char)48 and <= (char)57 ? c + 49 : c))]);

    /// <summary>A signed-in account with profile, consents, one period and one payment.</summary>
    private async Task<(ApiClient Client, Guid Id, string Tag)> SeededAdultAsync()
    {
        var tag = Token();
        var (client, id, _) = await Host.SignedInUserAsync("Ana", "Exporta" + tag);
        var profile = await client.PutAsync("/api/me/profile", new { nif = Dni, phone = "600123456", birthDate = PrivacyHost.Iso(Today.AddYears(-30)) });
        Assert.Equal(HttpStatusCode.NoContent, profile.StatusCode);
        var consents = await client.PutAsync("/api/me/consents", new { consents = new[] { new { type = "data_processing", granted = true, textVersion = "v1" }, new { type = "publish_data", granted = false, textVersion = "v1" } } });
        Assert.Equal(HttpStatusCode.NoContent, consents.StatusCode);
        await Host.AddPeriodAsync(id, DateTimeOffset.UtcNow.AddDays(-100), DateTimeOffset.UtcNow.AddDays(265), closed: false);
        await Host.AddPaymentAsync(id, DateTimeOffset.UtcNow.AddDays(-100), payerName: "Pagador " + tag, payerNif: "87654321X");
        return (client, id, tag);
    }

    [Fact]
    public async Task The_json_export_holds_the_data_of_every_module()
    {
        var (client, id, tag) = await SeededAdultAsync();
        using (client)
        {
            await Host.AddMailLogAsync(id, "sent", DateTimeOffset.UtcNow.AddDays(-3), "secreto-destino@example.test", "Asunto secreto " + tag);
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/me/deletion-request", new { reason = "Motivo " + tag })).StatusCode);

            var response = await client.GetAsync("/api/me/export");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains("attachment", response.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
            Assert.Contains(".json", response.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);

            var text = await response.Content.ReadAsStringAsync();
            var json = JsonDocument.Parse(text).RootElement;
            Assert.Equal(1, json.GetProperty("schemaVersion").GetInt32());

            var account = json.GetProperty("identity").GetProperty("account");
            Assert.Equal(id, account.GetProperty("accountId").GetGuid());
            Assert.Equal("Exporta" + tag, account.GetProperty("lastName").GetString());
            Assert.Equal(PrivacyHost.Iso(Today.AddYears(-30)), account.GetProperty("birthDate").GetString());
            Assert.True(json.GetProperty("identity").GetProperty("login").GetProperty("hasPassword").GetBoolean());
            Assert.True(json.GetProperty("identity").GetProperty("sessions").GetArrayLength() >= 1);

            var profile = json.GetProperty("membership").GetProperty("profile");
            Assert.Equal(Dni, profile.GetProperty("nif").GetString());
            Assert.Equal("600123456", profile.GetProperty("phone").GetString());

            var consents = json.GetProperty("membership").GetProperty("consents");
            Assert.Equal(2, consents.GetArrayLength());
            Assert.Contains(consents.EnumerateArray(), c => c.GetProperty("type").GetString() == "data_processing" && c.GetProperty("granted").GetBoolean());

            Assert.Equal(1, json.GetProperty("membership").GetProperty("periods").GetArrayLength());
            var payment = Assert.Single(json.GetProperty("membership").GetProperty("payments").EnumerateArray());
            Assert.Equal("Pagador " + tag, payment.GetProperty("payerName").GetString());
            Assert.Equal("87654321X", payment.GetProperty("payerNif").GetString());
            Assert.Equal(20m, payment.GetProperty("amountGross").GetDecimal());

            var mail = Assert.Single(json.GetProperty("emails").EnumerateArray());
            Assert.Equal("membership/welcome", mail.GetProperty("template").GetString());
            Assert.Equal("sent", mail.GetProperty("status").GetString());

            Assert.Equal("open", Assert.Single(json.GetProperty("deletionRequests").EnumerateArray()).GetProperty("status").GetString());

            // E-mail log metadata only: no address, subject or body.
            Assert.DoesNotContain("secreto-destino@example.test", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Asunto secreto", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_export_has_no_secrets_and_nothing_about_other_accounts()
    {
        var (client, _, _) = await SeededAdultAsync();
        var (other, otherId, otherTag) = await SeededAdultAsync();
        using (client)
        using (other)
        {
            await Host.AddMailLogAsync(otherId, "sent", DateTimeOffset.UtcNow);

            var text = await (await client.GetAsync("/api/me/export")).Content.ReadAsStringAsync();

            Assert.DoesNotContain("Exporta" + otherTag, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Pagador " + otherTag, text, StringComparison.Ordinal);
            Assert.DoesNotContain(otherId.ToString(), text, StringComparison.Ordinal);
            foreach (var secret in new[] { "passwordHash", "totpSecret", "securityStamp", "ipHash", "tokenHash", "concurrencyStamp" })
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task The_export_of_a_minor_includes_the_guardian_data_stored_about_them()
    {
        var (client, _, _) = await Host.SignedInUserAsync("Leo", "Menor" + Token());
        using (client)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/profile", new { birthDate = PrivacyHost.Iso(Today.AddYears(-15)) })).StatusCode);
            var saved = await client.PutAsync("/api/me/guardian-data", new { fullName = "Marta Pérez López", nif = Dni, email = "marta.tutora@example.test", phone = "600 123 456" });
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

            var json = JsonDocument.Parse(await (await client.GetAsync("/api/me/export")).Content.ReadAsStringAsync()).RootElement;

            var guardian = json.GetProperty("membership").GetProperty("guardian");
            Assert.Equal("Marta Pérez López", guardian.GetProperty("fullName").GetString());
            Assert.Equal(Dni, guardian.GetProperty("nif").GetString());
            Assert.Equal("marta.tutora@example.test", guardian.GetProperty("email").GetString());
            Assert.Equal("600123456", guardian.GetProperty("phone").GetString()!.Replace(" ", string.Empty, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_pdf_export_is_a_valid_pdf_and_is_audited()
    {
        var (client, id, _) = await SeededAdultAsync();
        using (client)
        {
            var response = await client.GetAsync("/api/me/export?format=pdf");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains(".pdf", response.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 1500, "the PDF is suspiciously small");
            Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, 5));
            Assert.Contains("%%EOF", System.Text.Encoding.ASCII.GetString(bytes, bytes.Length - 16, 16), StringComparison.Ordinal);

            Assert.Contains("account.data_exported", await Host.AuditActionsAsync(id.ToString()));
            var data = await Host.LastAuditDataAsync("account.data_exported", id.ToString());
            Assert.Contains("pdf", data, StringComparison.Ordinal);
            Assert.DoesNotContain(Dni, data, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_export_needs_a_session_and_a_known_format()
    {
        using (var anonymous = Host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/me/export")).StatusCode);
        }

        var (client, _, _) = await Host.SignedInUserAsync();
        using (client)
        {
            var bad = await client.GetAsync("/api/me/export?format=xml");
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            Assert.Equal("format_invalid", (await ApiClient.JsonAsync(bad)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task The_export_is_rate_limited_per_account()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using (client)
        {
            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me/export")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/api/me/export")).StatusCode);
        }
    }
}
