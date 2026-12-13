using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ams.Api.IntegrationTests;

/// <summary>M2.7: <c>/api/me/profile</c>, <c>/api/me/guardian-data</c> and <c>/api/me/consents</c>.</summary>
[Collection(ApiTestGroup.Name)]
public class MembershipEndpointsTests(ApiFixture fixture)
{
    private const string ValidDni = "12345678Z";
    private const string ValidNie = "X1234567L";

    private AuthHost Host => AuthHost.Shared(fixture);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>Born 13 years and a month ago: under 14 whatever the time zone.</summary>
    private static DateOnly Under14 => Today.AddYears(-13).AddDays(-30);

    /// <summary>15 years old.</summary>
    private static DateOnly Teen => Today.AddYears(-15);

    private static DateOnly Adult => Today.AddYears(-30);

    private async Task<(ApiClient Client, Guid AccountId)> SignedInUser(DateOnly? birthDate = null)
    {
        var email = await Host.RegisteredEmailAsync();
        var client = Host.NewClient();
        await client.SignInAsync(email);
        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));
        var id = me.GetProperty("id").GetGuid();
        if (birthDate is not null)
        {
            var response = await client.PutAsync("/api/me/profile", new { nif = birthDate.Value <= Today.AddYears(-18) ? "12345678Z" : null, phone = (string?)null, birthDate = birthDate.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        return (client, id);
    }

    private static object Answer(string type, bool granted, string version = "v1") => new { type, granted, textVersion = version };

    private static object Consents(params object[] answers) => new { consents = answers };

    private static async Task<string> ErrorCode(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = await ApiClient.JsonAsync(response);
        return json.GetProperty("errors").GetProperty(field)[0].GetString()!;
    }

    private async Task<T> Scalar<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync())!;
    }

    // ---- authentication and CSRF -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("GET", "/api/me/profile")]
    [InlineData("PUT", "/api/me/profile")]
    [InlineData("PUT", "/api/me/guardian-data")]
    [InlineData("DELETE", "/api/me/guardian-data")]
    [InlineData("POST", "/api/me/guardian-data/keep")]
    [InlineData("GET", "/api/me/consents")]
    [InlineData("PUT", "/api/me/consents")]
    public async Task Anonymous_requests_are_rejected(string method, string url)
    {
        using var client = Host.NewClient();
        var response = await client.SendAsync(new HttpMethod(method), url, method == "GET" || method == "DELETE" ? null : new { }, csrf: false);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("PUT", "/api/me/profile")]
    [InlineData("PUT", "/api/me/guardian-data")]
    [InlineData("DELETE", "/api/me/guardian-data")]
    [InlineData("POST", "/api/me/guardian-data/keep")]
    [InlineData("PUT", "/api/me/consents")]
    public async Task Mutations_require_the_csrf_header(string method, string url)
    {
        var (client, _) = await SignedInUser();
        using (client)
        {
            var body = method is "DELETE" ? null : new { };
            var missing = await client.SendAsync(new HttpMethod(method), url, body, csrf: false);
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            Assert.Equal("csrf_invalid", (await ApiClient.JsonAsync(missing)).GetProperty("code").GetString());

            var wrong = await client.SendAsync(new HttpMethod(method), url, body, csrfOverride: "wrong");
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        }
    }

    // ---- profile -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_account_has_an_empty_incomplete_profile()
    {
        var (client, _) = await SignedInUser();
        using (client)
        {
            var response = await client.GetAsync("/api/me/profile");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            var json = await ApiClient.JsonAsync(response);
            Assert.Equal(JsonValueKind.Null, json.GetProperty("nif").ValueKind);
            Assert.Equal(JsonValueKind.Null, json.GetProperty("phone").ValueKind);
            Assert.False(json.GetProperty("isMinor").GetBoolean());
            Assert.False(json.GetProperty("isUnder14").GetBoolean());
            Assert.False(json.GetProperty("profileComplete").GetBoolean());
            Assert.Equal(JsonValueKind.Null, json.GetProperty("guardian").ValueKind);
            Assert.False(json.GetProperty("guardianDecisionPending").GetBoolean());
        }
    }

    [Fact]
    public async Task Profile_is_saved_normalised_and_encrypted()
    {
        var (client, id) = await SignedInUser();
        using (client)
        {
            var saved = await client.PutAsync("/api/me/profile", new { nif = " 12345678-z ", phone = "+34 600 123 456", birthDate = Adult.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

            var json = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
            Assert.Equal(ValidDni, json.GetProperty("nif").GetString());
            Assert.Equal("+34 600 123 456", json.GetProperty("phone").GetString());
            Assert.Equal(Adult.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), json.GetProperty("birthDate").GetString());

            var rawNif = await Scalar<string>("SELECT nif FROM membership.members WHERE account_id = @id", ("id", id));
            var rawPhone = await Scalar<string>("SELECT phone FROM membership.members WHERE account_id = @id", ("id", id));
            Assert.DoesNotContain(ValidDni, rawNif, StringComparison.Ordinal);
            Assert.DoesNotContain("600", rawPhone, StringComparison.Ordinal);

            // NIE accepted; null clears.
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/profile", new { nif = ValidNie, phone = (string?)null })).StatusCode);
            json = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
            Assert.Equal(ValidNie, json.GetProperty("nif").GetString());
            Assert.Equal(JsonValueKind.Null, json.GetProperty("phone").ValueKind);
            Assert.Equal(Adult.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), json.GetProperty("birthDate").GetString()); // untouched when omitted
        }
    }

    [Fact]
    public async Task Profile_validation_returns_codes_per_field()
    {
        var (client, _) = await SignedInUser();
        using (client)
        {
            var response = await client.PutAsync("/api/me/profile", new { nif = "12345678A", phone = "12" });
            Assert.Equal("nif_invalid", await ErrorCode(response, "nif"));
            Assert.Equal("phone_invalid", (await ApiClient.JsonAsync(response)).GetProperty("errors").GetProperty("phone")[0].GetString());

            Assert.Equal("birth_date_future", await ErrorCode(await client.PutAsync("/api/me/profile", new { birthDate = Today.AddDays(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }), "birthDate"));
            Assert.Equal("birth_date_too_old", await ErrorCode(await client.PutAsync("/api/me/profile", new { birthDate = "1850-01-01" }), "birthDate"));
        }
    }

    [Fact]
    public async Task An_adult_must_give_and_keep_a_nif_while_a_minor_may_leave_it_blank()
    {
        var (adult, _) = await SignedInUser();
        using (adult)
        {
            var iso = Adult.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal("nif_required", await ErrorCode(await adult.PutAsync("/api/me/profile", new { phone = "600123456", birthDate = iso }), "nif"));
            Assert.Equal(HttpStatusCode.NoContent, (await adult.PutAsync("/api/me/profile", new { nif = ValidDni, birthDate = iso })).StatusCode);
            Assert.Equal("nif_required", await ErrorCode(await adult.PutAsync("/api/me/profile", new { phone = "600123456" }), "nif"));
        }

        var (minor, _) = await SignedInUser(Under14);
        using (minor)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await minor.PutAsync("/api/me/profile", new { phone = "600123456" })).StatusCode);
        }
    }

    [Fact]
    public async Task Birth_date_is_set_once()
    {
        var (client, _) = await SignedInUser(Adult);
        using (client)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/profile", new { nif = ValidDni, birthDate = Adult.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) })).StatusCode);
            Assert.Equal("birth_date_locked", await ErrorCode(await client.PutAsync("/api/me/profile", new { nif = ValidDni, birthDate = Adult.AddYears(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }), "birthDate"));
        }
    }

    [Fact]
    public async Task Profile_edits_write_audit_rows_without_sensitive_values()
    {
        var (client, id) = await SignedInUser();
        using (client)
        {
            await client.PutAsync("/api/me/profile", new { nif = ValidDni, phone = "600123456", birthDate = Adult.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
            var data = await Scalar<string>(
                "SELECT data::text FROM audit.audit_log WHERE action = 'member.profile_updated' AND entity_id = @id ORDER BY id DESC LIMIT 1",
                ("id", id.ToString()));
            Assert.Contains("nif", data, StringComparison.Ordinal);
            Assert.DoesNotContain(ValidDni, data, StringComparison.Ordinal);
            Assert.DoesNotContain("600123456", data, StringComparison.Ordinal);
            Assert.DoesNotContain(Adult.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), data, StringComparison.Ordinal);
        }
    }

    // ---- consents: adults --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Consents_list_has_one_entry_per_type_with_the_current_draft_text()
    {
        var (client, _) = await SignedInUser(Adult);
        using (client)
        {
            var response = await client.GetAsync("/api/me/consents");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var items = (await ApiClient.JsonAsync(response)).EnumerateArray().ToArray();
            Assert.Equal(["data_processing", "telegram", "photos", "publish_data", "newsletter"], items.Select(i => i.GetProperty("type").GetString()));
            foreach (var item in items)
            {
                Assert.Equal(JsonValueKind.Null, item.GetProperty("granted").ValueKind);
                Assert.Equal("v1", item.GetProperty("textVersion").GetString());
                Assert.Contains("BORRADOR", item.GetProperty("text").GetString(), StringComparison.Ordinal);
                Assert.Equal(JsonValueKind.Null, item.GetProperty("givenAt").ValueKind);
                Assert.False(item.GetProperty("givenByGuardian").GetBoolean());
                Assert.True(item.GetProperty("editableByUser").GetBoolean());
            }

            Assert.Equal(["data_processing"], items.Where(i => i.GetProperty("required").GetBoolean()).Select(i => i.GetProperty("type").GetString()));
        }
    }

    [Fact]
    public async Task Consents_cannot_be_answered_before_the_birth_date_is_known()
    {
        var (client, _) = await SignedInUser();
        using (client)
        {
            var items = (await ApiClient.JsonAsync(await client.GetAsync("/api/me/consents"))).EnumerateArray();
            Assert.All(items, i => Assert.False(i.GetProperty("editableByUser").GetBoolean()));
            Assert.Equal("birth_date_required", await ErrorCode(await client.PutAsync("/api/me/consents", Consents(Answer("photos", true))), "birthDate"));
        }
    }

    [Fact]
    public async Task Adult_answers_consents_and_the_profile_becomes_complete()
    {
        var (client, id) = await SignedInUser(Adult);
        using (client)
        {
            Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"))).GetProperty("profileComplete").GetBoolean());

            var response = await client.PutAsync("/api/me/consents", Consents(Answer("data_processing", true), Answer("photos", false), Answer("newsletter", true)));
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            var items = (await ApiClient.JsonAsync(await client.GetAsync("/api/me/consents"))).EnumerateArray().ToDictionary(i => i.GetProperty("type").GetString()!);
            Assert.True(items["data_processing"].GetProperty("granted").GetBoolean());
            Assert.False(items["photos"].GetProperty("granted").GetBoolean());
            Assert.True(items["newsletter"].GetProperty("granted").GetBoolean());
            Assert.Equal(JsonValueKind.Null, items["telegram"].GetProperty("granted").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, items["photos"].GetProperty("givenAt").ValueKind);
            Assert.False(items["photos"].GetProperty("givenByGuardian").GetBoolean());

            Assert.True((await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"))).GetProperty("profileComplete").GetBoolean());

            // Withdrawing the mandatory consent makes the profile incomplete again.
            await client.PutAsync("/api/me/consents", Consents(Answer("data_processing", false)));
            Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"))).GetProperty("profileComplete").GetBoolean());

            var audit = await Scalar<long>("SELECT count(*) FROM audit.audit_log WHERE action = 'consent.changed' AND entity_id = @id", ("id", id.ToString()));
            Assert.Equal(4, audit);
        }
    }

    [Fact]
    public async Task Consent_history_is_append_only()
    {
        var (client, id) = await SignedInUser(Adult);
        using (client)
        {
            await client.PutAsync("/api/me/consents", Consents(Answer("telegram", true)));
            await client.PutAsync("/api/me/consents", Consents(Answer("telegram", true))); // same answer: no new row
            await client.PutAsync("/api/me/consents", Consents(Answer("telegram", false)));
            await client.PutAsync("/api/me/consents", Consents(Answer("telegram", true)));

            Assert.Equal(3, await Scalar<long>("SELECT count(*) FROM membership.consents WHERE account_id = @id AND type = 'telegram'", ("id", id)));
            var given = await Scalar<Guid>("SELECT given_by_account_id FROM membership.consents WHERE account_id = @id LIMIT 1", ("id", id));
            Assert.Equal(id, given);

            var update = await Assert.ThrowsAsync<PostgresException>(() => Exec("UPDATE membership.consents SET granted = false WHERE account_id = @id", id));
            Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, update.SqlState);
            var delete = await Assert.ThrowsAsync<PostgresException>(() => Exec("DELETE FROM membership.consents WHERE account_id = @id", id));
            Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, delete.SqlState);
            await Assert.ThrowsAsync<PostgresException>(() => Exec("TRUNCATE membership.consents", id));
        }
    }

    private async Task Exec(string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Consent_input_is_validated()
    {
        var (client, id) = await SignedInUser(Adult);
        using (client)
        {
            Assert.Equal("text_version_stale", await ErrorCode(await client.PutAsync("/api/me/consents", Consents(Answer("photos", true, "v0"))), "consents"));
            Assert.Equal("consent_type_unknown", await ErrorCode(await client.PutAsync("/api/me/consents", Consents(Answer("marketing", true))), "consents"));
            Assert.Equal("consents_required", await ErrorCode(await client.PutAsync("/api/me/consents", Consents()), "consents"));
            Assert.Equal("consent_duplicate", await ErrorCode(await client.PutAsync("/api/me/consents", Consents(Answer("photos", true), Answer("photos", false))), "consents"));

            // All or nothing: a valid answer next to an invalid one is not stored.
            var mixed = await client.PutAsync("/api/me/consents", Consents(Answer("telegram", true), Answer("photos", true, "v0")));
            Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
            Assert.Equal(0, await Scalar<long>("SELECT count(*) FROM membership.consents WHERE account_id = @id", ("id", id)));

            var noBody = await client.SendAsync(HttpMethod.Put, "/api/me/consents", new { });
            Assert.Equal("body_required", await ErrorCode(noBody, "body"));
        }
    }

    // ---- minors ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Under_14_needs_guardian_data_before_consents_and_the_guardian_answers_for_them()
    {
        var (client, id) = await SignedInUser(Under14);
        using (client)
        {
            var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
            Assert.True(profile.GetProperty("isMinor").GetBoolean());
            Assert.True(profile.GetProperty("isUnder14").GetBoolean());
            Assert.False(profile.GetProperty("profileComplete").GetBoolean());

            var before = (await ApiClient.JsonAsync(await client.GetAsync("/api/me/consents"))).EnumerateArray();
            Assert.All(before, i => Assert.False(i.GetProperty("editableByUser").GetBoolean()));
            Assert.Equal("guardian_data_required", await ErrorCode(await client.PutAsync("/api/me/consents", Consents(Answer("data_processing", true))), "guardian"));

            // Guardian data validation.
            var bad = await client.PutAsync("/api/me/guardian-data", new { fullName = "Marta", nif = "bad", email = "nope", phone = "1" });
            Assert.Equal("guardian_name_incomplete", await ErrorCode(bad, "fullName"));
            var errors = (await ApiClient.JsonAsync(bad)).GetProperty("errors");
            Assert.Equal("guardian_nif_invalid", errors.GetProperty("nif")[0].GetString());
            Assert.Equal("guardian_email_invalid", errors.GetProperty("email")[0].GetString());
            Assert.Equal("guardian_phone_invalid", errors.GetProperty("phone")[0].GetString());

            var saved = await client.PutAsync("/api/me/guardian-data", new { fullName = "Marta Pérez López", nif = "12345678-z", email = "Marta@Example.test", phone = "600 123 456" });
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

            var rawName = await Scalar<string>("SELECT guardian_name FROM membership.members WHERE account_id = @id", ("id", id));
            var rawNif = await Scalar<string>("SELECT guardian_nif FROM membership.members WHERE account_id = @id", ("id", id));
            var rawEmail = await Scalar<string>("SELECT guardian_email FROM membership.members WHERE account_id = @id", ("id", id));
            Assert.DoesNotContain("Marta", rawName, StringComparison.Ordinal);
            Assert.DoesNotContain(ValidDni, rawNif, StringComparison.Ordinal);
            Assert.DoesNotContain("example", rawEmail, StringComparison.Ordinal);

            profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
            var guardian = profile.GetProperty("guardian");
            Assert.Equal("Marta Pérez López", guardian.GetProperty("fullName").GetString());
            Assert.Equal(ValidDni, guardian.GetProperty("nif").GetString());
            Assert.Equal("marta@example.test", guardian.GetProperty("email").GetString());
            Assert.Equal("600 123 456", guardian.GetProperty("phone").GetString());
            Assert.False(profile.GetProperty("profileComplete").GetBoolean()); // data_processing still missing
            Assert.False(profile.GetProperty("guardianDecisionPending").GetBoolean());

            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/consents", Consents(Answer("data_processing", true), Answer("photos", true)))).StatusCode);
            var items = (await ApiClient.JsonAsync(await client.GetAsync("/api/me/consents"))).EnumerateArray().ToDictionary(i => i.GetProperty("type").GetString()!);
            Assert.True(items["photos"].GetProperty("givenByGuardian").GetBoolean());
            Assert.True(items["photos"].GetProperty("editableByUser").GetBoolean());
            Assert.True((await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"))).GetProperty("profileComplete").GetBoolean());

            Assert.True(await Scalar<bool>("SELECT given_by_guardian FROM membership.consents WHERE account_id = @id LIMIT 1", ("id", id)));

            // Audit rows exist and never carry guardian values.
            var data = await Scalar<string>("SELECT string_agg(coalesce(data::text, '') || action, ',') FROM audit.audit_log WHERE entity_id = @id", ("id", id.ToString()));
            Assert.Contains("member.guardian_saved", data, StringComparison.Ordinal);
            Assert.DoesNotContain("Marta", data, StringComparison.Ordinal);
            Assert.DoesNotContain(ValidDni, data, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Fourteen_to_seventeen_answer_themselves_but_still_need_guardian_data_to_complete_the_profile()
    {
        var (client, _) = await SignedInUser(Teen);
        using (client)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/consents", Consents(Answer("data_processing", true)))).StatusCode);
            var items = (await ApiClient.JsonAsync(await client.GetAsync("/api/me/consents"))).EnumerateArray().ToDictionary(i => i.GetProperty("type").GetString()!);
            Assert.False(items["data_processing"].GetProperty("givenByGuardian").GetBoolean());

            var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
            Assert.True(profile.GetProperty("isMinor").GetBoolean());
            Assert.False(profile.GetProperty("isUnder14").GetBoolean());
            Assert.False(profile.GetProperty("profileComplete").GetBoolean());

            await client.PutAsync("/api/me/guardian-data", new { fullName = "Luis Gómez Ruiz", nif = ValidNie, email = "luis@example.test" });
            Assert.True((await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"))).GetProperty("profileComplete").GetBoolean());
        }
    }

    // ---- guardian data at 18 -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Adults_cannot_add_guardian_data_and_minors_cannot_delete_or_keep_it()
    {
        var (adult, _) = await SignedInUser(Adult);
        using (adult)
        {
            var response = await adult.PutAsync("/api/me/guardian-data", new { fullName = "Marta Pérez López", nif = ValidDni, email = "m@example.test" });
            Assert.Equal("not_a_minor", await ErrorCode(response, "guardian"));
            Assert.Equal(HttpStatusCode.NoContent, (await adult.DeleteAsync("/api/me/guardian-data")).StatusCode); // nothing to delete: idempotent
            Assert.Equal("no_guardian_data", await ErrorCode(await adult.PostAsync("/api/me/guardian-data/keep"), "guardian"));
        }

        var (minor, _) = await SignedInUser(Teen);
        using (minor)
        {
            await minor.PutAsync("/api/me/guardian-data", new { fullName = "Luis Gómez Ruiz", nif = ValidDni, email = "l@example.test" });
            Assert.Equal("still_minor", await ErrorCode(await minor.DeleteAsync("/api/me/guardian-data"), "guardian"));
            Assert.Equal("still_minor", await ErrorCode(await minor.PostAsync("/api/me/guardian-data/keep"), "guardian"));
            Assert.NotEqual(JsonValueKind.Null, (await ApiClient.JsonAsync(await minor.GetAsync("/api/me/profile"))).GetProperty("guardian").ValueKind);
        }
    }

    [Theory]
    [InlineData("keep")]
    [InlineData("delete")]
    public async Task At_18_the_member_keeps_or_deletes_the_guardian_data(string decision)
    {
        var (client, id) = await SignedInUser(Teen);
        using (client)
        {
            await client.PutAsync("/api/me/guardian-data", new { fullName = "Luis Gómez Ruiz", nif = ValidDni, email = "l@example.test", phone = "600123456" });
            Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"))).GetProperty("guardianDecisionPending").GetBoolean());

            // Time travel: the person is now an adult (the host runs on the system clock).
            await using (var scope = fixture.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
                var account = await db.Accounts.FindAsync(id);
                account!.BirthDate = Adult;
                await db.SaveChangesAsync();
            }

            var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
            Assert.False(profile.GetProperty("isMinor").GetBoolean());
            Assert.True(profile.GetProperty("guardianDecisionPending").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, profile.GetProperty("guardian").ValueKind);

            if (decision == "keep")
            {
                Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/me/guardian-data/keep")).StatusCode);
                profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
                Assert.False(profile.GetProperty("guardianDecisionPending").GetBoolean());
                Assert.NotEqual(JsonValueKind.Null, profile.GetProperty("guardian").ValueKind);
            }
            else
            {
                Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/me/guardian-data")).StatusCode);
                profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
                Assert.False(profile.GetProperty("guardianDecisionPending").GetBoolean());
                Assert.Equal(JsonValueKind.Null, profile.GetProperty("guardian").ValueKind);
                Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/me/guardian-data")).StatusCode);
                Assert.Equal(DBNull.Value, await Scalar<object>("SELECT coalesce(guardian_name, NULL) FROM membership.members WHERE account_id = @id", ("id", id)));
            }

            var action = await Scalar<long>("SELECT count(*) FROM audit.audit_log WHERE entity_id = @id AND action = @a", ("id", id.ToString()), ("a", decision == "keep" ? "member.guardian_kept" : "member.guardian_deleted"));
            Assert.Equal(1, action);
        }
    }
}
