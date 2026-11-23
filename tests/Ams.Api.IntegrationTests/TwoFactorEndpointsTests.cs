using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ams.Api.IntegrationTests;

/// <summary>Optional TOTP second factor: setup, confirmation, two-step login, recovery codes, lockout and disabling.</summary>
[Collection(ApiTestGroup.Name)]
public class TwoFactorEndpointsTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private sealed record Enabled(string Email, string Secret, string[] RecoveryCodes);

    /// <summary>
    /// Codes are single use per time step and the host runs on the real clock, so tests walk through the accepted window
    /// (offsets -1, 0, +1) for the TOTP codes they need and use recovery codes for anything beyond.
    /// </summary>
    private static string Code(string secret, int offset) => Totp.Compute(secret, Totp.StepOf(DateTimeOffset.UtcNow) + offset);

    private async Task<(ApiClient Client, Enabled State)> EnableAsync()
    {
        var email = await Host.RegisteredEmailAsync();
        var client = Host.NewClient();
        await client.SignInAsync(email);

        var setup = await client.PostAsync("/api/me/2fa/setup", new { password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var secret = (await ApiClient.JsonAsync(setup)).GetProperty("secret").GetString()!;

        var confirm = await client.PostAsync("/api/me/2fa/confirm", new { code = Code(secret, -1) });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var codes = (await ApiClient.JsonAsync(confirm)).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return (client, new Enabled(email, secret, codes));
    }

    private static async Task<string> TicketAsync(ApiClient client, string email, bool rememberMe = false, string? returnUrl = null)
    {
        var response = await client.LoginAsync(email, AuthHost.Password, rememberMe, returnUrl: returnUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await ApiClient.JsonAsync(response);
        Assert.Equal("2fa_required", json.GetProperty("status").GetString());
        return json.GetProperty("ticket").GetString()!;
    }

    private static Task<HttpResponseMessage> SecondStepAsync(ApiClient client, string ticket, string code) =>
        client.PostAsync("/api/auth/login/2fa", new { ticket, code }, csrf: false);

    private async Task<T> InDbAsync<T>(Func<IdentityDbContext, Task<T>> action)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    private async Task<string?> ScalarAsync(string sql, string email)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("e", email);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    [Fact]
    public async Task Setup_returns_an_otpauth_uri_and_needs_the_password_and_a_session()
    {
        var email = await Host.RegisteredEmailAsync();
        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/me/2fa/setup", new { password = AuthHost.Password }, csrf: false)).StatusCode);

        using var client = Host.NewClient();
        await client.SignInAsync(email);
        var wrong = await client.PostAsync("/api/me/2fa/setup", new { password = "not the password" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("invalid_password", (await ApiClient.JsonAsync(wrong)).GetProperty("code").GetString());

        var json = await ApiClient.JsonAsync(await client.PostAsync("/api/me/2fa/setup", new { password = AuthHost.Password }));
        var secret = json.GetProperty("secret").GetString()!;
        Assert.Matches("^[A-Z2-7]{32}$", secret);
        var uri = json.GetProperty("otpAuthUri").GetString()!;
        Assert.StartsWith("otpauth://totp/AMS:", uri, StringComparison.Ordinal);
        Assert.Contains("secret=" + secret, uri, StringComparison.Ordinal);

        // Not enabled until confirmed: login stays single-step.
        Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/me/2fa"))).GetProperty("enabled").GetBoolean());
        using var other = Host.NewClient();
        await other.SignInAsync(email);
    }

    [Fact]
    public async Task Confirming_enables_2fa_and_returns_ten_recovery_codes_stored_hashed_and_the_secret_encrypted()
    {
        var (client, state) = await EnableAsync();
        using var _ = client;

        Assert.Equal(10, state.RecoveryCodes.Length);
        Assert.Equal(10, state.RecoveryCodes.Distinct().Count());
        var status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/2fa"));
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.Equal(10, status.GetProperty("recoveryCodesRemaining").GetInt32());
        Assert.True((await ApiClient.JsonAsync(await client.GetAsync("/api/me"))).GetProperty("twoFactorEnabled").GetBoolean());

        var stored = await ScalarAsync("SELECT totp_secret FROM identity.credentials WHERE login_email = @e", state.Email);
        Assert.False(string.IsNullOrEmpty(stored));
        Assert.DoesNotContain(state.Secret, stored, StringComparison.Ordinal);

        var hashes = await ScalarAsync(
            "SELECT string_agg(code_hash, ',') FROM identity.recovery_codes r JOIN identity.credentials c ON c.account_id = r.account_id WHERE c.login_email = @e",
            state.Email);
        Assert.NotNull(hashes);
        Assert.All(state.RecoveryCodes, code => Assert.DoesNotContain(code.Replace("-", string.Empty, StringComparison.Ordinal), hashes, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_wrong_confirmation_code_does_not_enable_2fa_and_setup_is_refused_once_enabled()
    {
        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/me/2fa/confirm", new { code = "123456" })).StatusCode); // nothing pending

        var secret = (await ApiClient.JsonAsync(await client.PostAsync("/api/me/2fa/setup", new { password = AuthHost.Password }))).GetProperty("secret").GetString()!;
        var valid = new[] { Code(secret, -1), Code(secret, 0), Code(secret, 1) };
        var wrongCode = Enumerable.Range(0, 1_000_000).Select(n => n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)).First(c => !valid.Contains(c));
        var wrong = await client.PostAsync("/api/me/2fa/confirm", new { code = wrongCode });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("invalid_two_factor_code", (await ApiClient.JsonAsync(wrong)).GetProperty("code").GetString());
        Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/me/2fa"))).GetProperty("enabled").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/me/2fa/confirm", new { code = Code(secret, 0) })).StatusCode);
        var again = await client.PostAsync("/api/me/2fa/setup", new { password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("two_factor_already_enabled", (await ApiClient.JsonAsync(again)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Login_asks_for_the_second_step_without_creating_a_session_and_a_code_works_only_once()
    {
        var (setupClient, state) = await EnableAsync();
        setupClient.Dispose();
        using var client = Host.NewClient();
        var ticket = await TicketAsync(client, state.Email);
        Assert.DoesNotContain("__Host-ams", client.Cookies.Keys);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);

        var ok = await SecondStepAsync(client, ticket, Code(state.Secret, 0));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains(client.LastSetCookies, c => c.StartsWith("__Host-ams=", StringComparison.Ordinal));
        Assert.Equal(state.Email, (await ApiClient.JsonAsync(ok)).GetProperty("me").GetProperty("loginEmail").GetString());
        await client.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);

        // The same code cannot be replayed (RFC 6238 section 5.2); the next step's code still works.
        using var replay = Host.NewClient();
        var ticket2 = await TicketAsync(replay, state.Email);
        var replayed = await SecondStepAsync(replay, ticket2, Code(state.Secret, 0));
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        Assert.Equal("invalid_two_factor_code", (await ApiClient.JsonAsync(replayed)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await SecondStepAsync(replay, ticket2, Code(state.Secret, 1))).StatusCode);
    }

    [Fact]
    public async Task The_ticket_keeps_remember_me_and_the_return_url_and_rejects_tampering()
    {
        var (setupClient, state) = await EnableAsync();
        setupClient.Dispose();
        using var client = Host.NewClient();
        var ticket = await TicketAsync(client, state.Email, rememberMe: true, returnUrl: "/cuenta/completar");

        var bad = await SecondStepAsync(client, ticket + "x", Code(state.Secret, 0));
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        Assert.Equal("invalid_ticket", (await ApiClient.JsonAsync(bad)).GetProperty("code").GetString());

        var ok = await SecondStepAsync(client, ticket, Code(state.Secret, 0));
        Assert.Equal("/cuenta/completar", (await ApiClient.JsonAsync(ok)).GetProperty("returnUrl").GetString());
        Assert.Contains(client.LastSetCookies, c => c.StartsWith("__Host-ams=", StringComparison.Ordinal) && c.Contains("expires=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_recovery_code_logs_in_once_and_is_then_spent()
    {
        var (setupClient, state) = await EnableAsync();
        setupClient.Dispose();
        using var client = Host.NewClient();
        var recovery = state.RecoveryCodes[0];

        var ok = await SecondStepAsync(client, await TicketAsync(client, state.Email), recovery.ToLowerInvariant());
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        using var again = Host.NewClient();
        var spent = await SecondStepAsync(again, await TicketAsync(again, state.Email), recovery);
        Assert.Equal(HttpStatusCode.Unauthorized, spent.StatusCode);

        await client.RefreshCsrfAsync();
        Assert.Equal(9, (await ApiClient.JsonAsync(await client.GetAsync("/api/me/2fa"))).GetProperty("recoveryCodesRemaining").GetInt32());
    }

    [Fact]
    public async Task Wrong_codes_lock_the_account_after_five_failures_even_for_the_right_code()
    {
        var (setupClient, state) = await EnableAsync();
        setupClient.Dispose();
        using var client = Host.NewClient();
        var ticket = await TicketAsync(client, state.Email);

        var valid = new[] { Code(state.Secret, -1), Code(state.Secret, 0), Code(state.Secret, 1) };
        var wrongCode = Enumerable.Range(0, 1_000_000).Select(n => n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)).First(c => !valid.Contains(c));
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SecondStepAsync(client, ticket, wrongCode)).StatusCode);
        }

        var locked = await SecondStepAsync(client, ticket, Code(state.Secret, 0));
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Equal("invalid_two_factor_code", (await ApiClient.JsonAsync(locked)).GetProperty("code").GetString());

        var until = await InDbAsync(db => db.Credentials.AsNoTracking().Where(c => c.UserName == state.Email).Select(c => c.LockoutEnd).FirstAsync());
        Assert.True(until > DateTimeOffset.UtcNow.AddMinutes(14));

        // The password step reports the generic error from now on.
        using var password = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await password.LoginAsync(state.Email, AuthHost.Password)).StatusCode);
    }

    [Fact]
    public async Task A_correct_password_does_not_reset_the_code_attempt_counter()
    {
        var (setupClient, state) = await EnableAsync();
        setupClient.Dispose();
        var valid = new[] { Code(state.Secret, -1), Code(state.Secret, 0), Code(state.Secret, 1) };
        var wrongCode = Enumerable.Range(0, 1_000_000).Select(n => n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)).First(c => !valid.Contains(c));

        // 2 wrong codes, a fresh password step, 2 more wrong codes: the counter keeps adding up (4), it is not cleared by the password.
        using var client = Host.NewClient();
        var ticket = await TicketAsync(client, state.Email);
        for (var i = 0; i < 2; i++)
        {
            await SecondStepAsync(client, ticket, wrongCode);
        }

        var ticket2 = await TicketAsync(client, state.Email);
        for (var i = 0; i < 2; i++)
        {
            await SecondStepAsync(client, ticket2, wrongCode);
        }

        Assert.Equal(4, await InDbAsync(db => db.Credentials.AsNoTracking().Where(c => c.UserName == state.Email).Select(c => c.AccessFailedCount).FirstAsync()));
    }

    [Fact]
    public async Task A_ticket_dies_when_the_password_changes()
    {
        var (setupClient, state) = await EnableAsync();
        using var client = Host.NewClient();
        var ticket = await TicketAsync(client, state.Email);

        var changed = await setupClient.PutAsync("/api/me/password", new { currentPassword = AuthHost.Password, newPassword = "another perfectly fine passphrase" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        setupClient.Dispose();

        var stale = await SecondStepAsync(client, ticket, Code(state.Secret, 1));
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal("invalid_ticket", (await ApiClient.JsonAsync(stale)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Disabling_needs_password_and_a_code_and_removes_the_second_step()
    {
        var (client, state) = await EnableAsync();
        using var _ = client;

        var wrongPassword = await client.PostAsync("/api/me/2fa/disable", new { password = "nope nope nope nope", code = state.RecoveryCodes[0] });
        Assert.Equal("invalid_password", (await ApiClient.JsonAsync(wrongPassword)).GetProperty("code").GetString());
        var wrongCode = await client.PostAsync("/api/me/2fa/disable", new { password = AuthHost.Password, code = "ABCD-EFGH-JKLM" });
        Assert.Equal("invalid_two_factor_code", (await ApiClient.JsonAsync(wrongCode)).GetProperty("code").GetString());
        Assert.True((await ApiClient.JsonAsync(await client.GetAsync("/api/me/2fa"))).GetProperty("enabled").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/me/2fa/disable", new { password = AuthHost.Password, code = state.RecoveryCodes[0] })).StatusCode);
        Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/me/2fa"))).GetProperty("enabled").GetBoolean());
        Assert.Equal("0", await ScalarAsync(
            "SELECT count(*) FROM identity.recovery_codes r JOIN identity.credentials c ON c.account_id = r.account_id WHERE c.login_email = @e", state.Email));
        Assert.True(string.IsNullOrEmpty(await ScalarAsync("SELECT totp_secret FROM identity.credentials WHERE login_email = @e", state.Email)));

        using var login = Host.NewClient();
        await login.SignInAsync(state.Email); // single step again
        var again = await client.PostAsync("/api/me/2fa/disable", new { password = AuthHost.Password, code = "123456" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task New_recovery_codes_replace_the_old_ones()
    {
        var (client, state) = await EnableAsync();
        using var _ = client;

        var response = await client.PostAsync("/api/me/2fa/recovery-codes", new { password = AuthHost.Password, code = state.RecoveryCodes[1] });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fresh = (await ApiClient.JsonAsync(response)).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(10, fresh.Length);
        Assert.Empty(fresh.Intersect(state.RecoveryCodes));

        using var login = Host.NewClient();
        var old = await SecondStepAsync(login, await TicketAsync(login, state.Email), state.RecoveryCodes[2]);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        using var login2 = Host.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await SecondStepAsync(login2, await TicketAsync(login2, state.Email), fresh[0])).StatusCode);
    }

    [Fact]
    public async Task The_second_step_is_rate_limited_per_client_ip()
    {
        using var host = new AuthHost(fixture, authIpPerMinute: 3);
        using var client = host.NewClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await SecondStepAsync(client, "x", "000000")).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task An_empty_body_is_a_validation_error()
    {
        using var client = Host.NewClient();
        var response = await SecondStepAsync(client, string.Empty, string.Empty);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(JsonValueKind.Array, (await ApiClient.JsonAsync(response)).GetProperty("errors").GetProperty("ticket").ValueKind);
    }
}
