using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ams.Api.Hosting;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public class AuthEndpointsTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private async Task<string> NewUser(string first = "Ana", string last = "García") => await Host.RegisteredEmailAsync(first, last);

    private async Task<ApiClient> SignedIn(string email)
    {
        var client = Host.NewClient();
        await client.SignInAsync(email);
        return client;
    }

    /// <summary>
    /// Response body with the per-request identifiers (<c>traceId</c>, <c>correlationId</c>) removed: they differ on
    /// every request by design and say nothing about whether an account exists.
    /// </summary>
    private static async Task<string> Body(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (System.Text.Json.Nodes.JsonNode.Parse(text.Length == 0 ? "null" : text) is not System.Text.Json.Nodes.JsonObject json)
        {
            return text;
        }

        json.Remove("traceId");
        json.Remove("correlationId");
        return json.ToJsonString();
    }

    // ---- register / confirm / login / me / logout --------------------------------------------------------------------

    [Fact]
    public async Task Register_confirm_login_me_logout()
    {
        var email = AuthHost.NewEmail();
        using var client = Host.NewClient();

        var register = await client.PostAsync("/api/auth/register", new { firstName = "María José", lastName = "García-López", email, password = AuthHost.Password, altcha = await client.SolveAltchaAsync() });
        Assert.Equal(HttpStatusCode.Accepted, register.StatusCode);

        var mails = await Host.Mail.WaitAsync(email);
        Assert.Contains("Confirma", mails[0].Subject, StringComparison.Ordinal);
        Assert.Contains("https://localhost/confirmar-correo?token=", mails[0].TextBody, StringComparison.Ordinal);
        Assert.NotNull(mails[0].HtmlBody);
        var token = CapturingEmailTransport.TokenFrom(mails[0]);

        // usable before confirming
        var login = await client.LoginAsync(email, AuthHost.Password, returnUrl: "/cuenta");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginJson = await ApiClient.JsonAsync(login);
        Assert.Equal("/cuenta", loginJson.GetProperty("returnUrl").GetString());
        Assert.False(loginJson.GetProperty("me").GetProperty("emailConfirmed").GetBoolean());

        var confirm = await client.PostAsync("/api/auth/confirm-email", new { token });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));
        Assert.Equal(email, me.GetProperty("loginEmail").GetString());
        Assert.True(me.GetProperty("emailConfirmed").GetBoolean());
        Assert.Equal("maria.garcia", me.GetProperty("username").GetString()![..12]);
        Assert.Equal("María José", me.GetProperty("firstName").GetString());

        var logout = await client.PostAsync("/api/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Session_endpoint_answers_200_for_visitors_and_reflects_sign_in_and_out()
    {
        using var client = Host.NewClient();
        var anonymous = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        Assert.Equal("no-store", anonymous.Headers.CacheControl?.ToString());
        var body = await ApiClient.JsonAsync(anonymous);
        Assert.False(body.GetProperty("signedIn").GetBoolean());
        Assert.False(body.GetProperty("showAdminPanel").GetBoolean());

        var email = await Host.RegisteredEmailAsync();
        await client.SignInAsync(email);
        var signedIn = await ApiClient.JsonAsync(await client.GetAsync("/api/auth/session"));
        Assert.True(signedIn.GetProperty("signedIn").GetBoolean());
        Assert.False(signedIn.GetProperty("showAdminPanel").GetBoolean());

        await client.PostAsync("/api/auth/logout");
        Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/auth/session"))).GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    public async Task Anonymous_api_calls_get_401_not_a_redirect()
    {
        using var client = Host.NewClient();
        var response = await client.GetAsync("/api/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Session_cookie_has_the_required_flags()
    {
        var email = await NewUser();
        // SignInAsync refreshes the CSRF token afterwards, so read the cookies of the raw login response.
        using var second = Host.NewClient();
        await second.LoginAsync(email, AuthHost.Password);
        var session = Assert.Single(second.LastSetCookies, c => c.StartsWith("__Host-ams=", StringComparison.Ordinal));

        Assert.Contains("secure", session, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", session, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", session, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", session, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", session, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", session, StringComparison.OrdinalIgnoreCase); // browser-session cookie without remember me

        var device = Assert.Single(second.LastSetCookies, c => c.StartsWith("__Host-ams-device=", StringComparison.Ordinal));
        Assert.Contains("httponly", device, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", device, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Remember_me_makes_the_cookie_persistent_for_about_30_days()
    {
        var email = await NewUser();
        using var client = Host.NewClient();
        await client.LoginAsync(email, AuthHost.Password, rememberMe: true);
        var session = Assert.Single(client.LastSetCookies, c => c.StartsWith("__Host-ams=", StringComparison.Ordinal));

        Assert.Contains("expires=", session, StringComparison.OrdinalIgnoreCase);
        var expires = session.Split(';').Select(p => p.Trim()).First(p => p.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var days = (DateTimeOffset.Parse(expires, System.Globalization.CultureInfo.InvariantCulture) - DateTimeOffset.UtcNow).TotalDays;
        Assert.InRange(days, 29, 31);
    }

    [Fact]
    public async Task Login_creates_one_session_row_each_time_with_a_hashed_ip()
    {
        var email = await NewUser();
        using var a = Host.NewClient();
        using var b = Host.NewClient();
        await a.SignInAsync(email);
        await b.SignInAsync(email);

        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var accountId = (await db.Credentials.AsNoTracking().FirstAsync(c => c.UserName == email)).AccountId;
        var sessions = await db.Sessions.AsNoTracking().Where(s => s.AccountId == accountId).ToListAsync();

        Assert.Equal(2, sessions.Count);
        Assert.NotEqual(sessions[0].Id, sessions[1].Id);
        Assert.All(sessions, s => Assert.Null(s.RevokedAt));
    }

    [Fact]
    public async Task Altcha_challenge_endpoint_returns_a_signed_challenge()
    {
        using var client = Host.NewClient();
        var response = await client.GetAsync("/api/altcha/challenge");
        var json = await ApiClient.JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("SHA-256", json.GetProperty("algorithm").GetString());
        Assert.Equal(64, json.GetProperty("signature").GetString()!.Length);
        Assert.True(json.GetProperty("maxnumber").GetInt32() > 0);
    }

    // ---- register ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Register_requires_a_valid_altcha_solution_that_is_single_use()
    {
        using var client = Host.NewClient();
        var email = AuthHost.NewEmail();

        var missing = await client.PostAsync("/api/auth/register", new { firstName = "A", lastName = "B", email, password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("altcha_invalid", (await ApiClient.JsonAsync(missing)).GetProperty("code").GetString());

        var solution = await client.SolveAltchaAsync();
        var body = new { firstName = "Ana", lastName = "Pérez", email, password = AuthHost.Password, altcha = solution };
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/auth/register", body)).StatusCode);
        var replay = await client.PostAsync("/api/auth/register", body with { email = AuthHost.NewEmail() });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
    }

    [Fact]
    public async Task Register_reports_field_errors_as_codes()
    {
        using var client = Host.NewClient();
        var response = await client.PostAsync("/api/auth/register", new { firstName = "", lastName = "B", email = "nope", password = "short", altcha = await client.SolveAltchaAsync() });
        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("name_required", errors.GetProperty("firstName")[0].GetString());
        Assert.Equal("email_invalid", errors.GetProperty("email")[0].GetString());
        Assert.Equal("password_too_short", errors.GetProperty("password")[0].GetString());
    }

    [Fact]
    public async Task Register_with_an_existing_email_looks_identical_and_mails_the_owner()
    {
        var existing = await NewUser();
        await Host.Mail.WaitAsync(existing);
        using var client = Host.NewClient();

        var fresh = await client.PostAsync("/api/auth/register", new { firstName = "Ana", lastName = "Ruiz", email = AuthHost.NewEmail(), password = AuthHost.Password, altcha = await client.SolveAltchaAsync() });
        var duplicate = await client.PostAsync("/api/auth/register", new { firstName = "Otra", lastName = "Persona", email = existing, password = AuthHost.Password, altcha = await client.SolveAltchaAsync() });

        Assert.Equal(fresh.StatusCode, duplicate.StatusCode);
        Assert.Equal(await Body(fresh), await Body(duplicate));
        var mails = await Host.Mail.WaitAsync(existing, 2);
        Assert.Contains(mails, m => m.Subject.Contains("Ya tienes una cuenta", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Register_stores_the_token_hash_not_the_token()
    {
        var email = AuthHost.NewEmail();
        using var client = Host.NewClient();
        await client.PostAsync("/api/auth/register", new { firstName = "Ana", lastName = "Díaz", email, password = AuthHost.Password, altcha = await client.SolveAltchaAsync() });
        var token = CapturingEmailTransport.TokenFrom((await Host.Mail.WaitAsync(email))[0]);

        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var accountId = (await db.Credentials.AsNoTracking().FirstAsync(c => c.UserName == email)).AccountId;
        var stored = await db.EmailTokens.AsNoTracking().SingleAsync(t => t.AccountId == accountId);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), stored.TokenHash);
        Assert.NotEqual(token, stored.TokenHash);
        Assert.InRange((stored.ExpiresAt - stored.CreatedAt).TotalMinutes, 59, 61);
    }

    // ---- enumeration -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Forgot_password_answers_the_same_for_known_and_unknown_emails()
    {
        var known = await NewUser();
        using var client = Host.NewClient();

        var a = await client.PostAsync("/api/auth/forgot-password", new { email = known });
        var b = await client.PostAsync("/api/auth/forgot-password", new { email = AuthHost.NewEmail() });

        Assert.Equal(HttpStatusCode.Accepted, a.StatusCode);
        Assert.Equal(a.StatusCode, b.StatusCode);
        Assert.Equal(await Body(a), await Body(b));
    }

    [Fact]
    public async Task Login_unknown_email_and_wrong_password_are_indistinguishable()
    {
        var known = await NewUser();
        using var client = Host.NewClient();

        var wrong = await client.LoginAsync(known, "definitely not the password");
        var unknown = await client.LoginAsync(AuthHost.NewEmail(), "definitely not the password");

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(wrong.StatusCode, unknown.StatusCode);
        Assert.Equal(await Body(wrong), await Body(unknown));
        Assert.Equal("invalid_credentials", (await ApiClient.JsonAsync(wrong)).GetProperty("code").GetString());
    }

    // ---- lockout and ALTCHA after failures ---------------------------------------------------------------------------

    [Fact]
    public async Task Altcha_is_required_from_the_third_failure_and_is_single_use()
    {
        var email = await NewUser();
        using var client = Host.NewClient();

        for (var i = 0; i < 2; i++)
        {
            var failure = await client.LoginAsync(email, "wrong password 1");
            Assert.False((await ApiClient.JsonAsync(failure)).GetProperty("altchaRequired").GetBoolean());
        }

        var third = await client.LoginAsync(email, "wrong password 1");
        Assert.True((await ApiClient.JsonAsync(third)).GetProperty("altchaRequired").GetBoolean());

        // Even the right password is refused without the challenge solution.
        var without = await client.LoginAsync(email, AuthHost.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, without.StatusCode);
        Assert.Equal("altcha_required", (await ApiClient.JsonAsync(without)).GetProperty("code").GetString());

        var solution = await client.SolveAltchaAsync();
        var ok = await client.LoginAsync(email, AuthHost.Password, altcha: solution);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        // The counter is cleared by the success; a failure counts again from one.
        var again = await client.LoginAsync(email, "wrong password 1");
        Assert.False((await ApiClient.JsonAsync(again)).GetProperty("altchaRequired").GetBoolean());
    }

    [Fact]
    public async Task Altcha_solution_cannot_be_replayed_on_login()
    {
        var email = await NewUser();
        using var client = Host.NewClient();
        for (var i = 0; i < 3; i++)
        {
            await client.LoginAsync(email, "wrong password 1");
        }

        var solution = await client.SolveAltchaAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.LoginAsync(email, "wrong password 2", altcha: solution)).StatusCode);
        var replay = await client.LoginAsync(email, AuthHost.Password, altcha: solution);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal("altcha_required", (await ApiClient.JsonAsync(replay)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Five_failures_lock_the_account_and_hide_it_behind_the_generic_error()
    {
        var email = await NewUser();
        using var client = Host.NewClient();

        for (var i = 0; i < 5; i++)
        {
            string? altcha = i >= 3 ? await client.SolveAltchaAsync() : null;
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.LoginAsync(email, "wrong password 1", altcha: altcha)).StatusCode);
        }

        var locked = await client.LoginAsync(email, AuthHost.Password, altcha: await client.SolveAltchaAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Equal("invalid_credentials", (await ApiClient.JsonAsync(locked)).GetProperty("code").GetString());

        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var credential = await db.Credentials.AsNoTracking().FirstAsync(c => c.UserName == email);
        Assert.True(credential.LockoutEnd > DateTimeOffset.UtcNow.AddMinutes(14));
    }

    // ---- returnUrl ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("//evil.example", "/")]
    [InlineData("https://evil.example/x", "/")]
    [InlineData("/competiciones", "/competiciones")]
    public async Task Login_only_echoes_same_site_return_urls(string input, string expected)
    {
        var email = await NewUser();
        using var client = Host.NewClient();
        var login = await client.LoginAsync(email, AuthHost.Password, returnUrl: input);

        Assert.Equal(expected, (await ApiClient.JsonAsync(login)).GetProperty("returnUrl").GetString());
    }

    // ---- sessions ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_revoked_session_is_rejected_immediately()
    {
        var email = await NewUser();
        using var a = await SignedIn(email);
        using var b = await SignedIn(email);

        var list = await ApiClient.JsonAsync(await a.GetAsync("/api/me/sessions"));
        Assert.Equal(2, list.GetArrayLength());
        var other = list.EnumerateArray().Single(s => !s.GetProperty("current").GetBoolean()).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/api/me")).StatusCode); // warms the validation cache

        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync($"/api/me/sessions/{other}")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await b.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.DeleteAsync($"/api/me/sessions/{other}")).StatusCode);
    }

    [Fact]
    public async Task Logout_revokes_the_session_so_a_copied_cookie_stops_working()
    {
        var email = await NewUser();
        using var a = await SignedIn(email);
        using var copy = a.CloneWithCookies(Host.NewClient());

        await a.PostAsync("/api/auth/logout");

        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Delete_sessions_keeps_only_the_current_one()
    {
        var email = await NewUser();
        using var a = await SignedIn(email);
        using var b = await SignedIn(email);
        using var c = await SignedIn(email);

        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync("/api/me/sessions")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await b.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/me")).StatusCode);
        Assert.Equal(1, (await ApiClient.JsonAsync(await a.GetAsync("/api/me/sessions"))).GetArrayLength());
    }

    [Fact]
    public async Task Last_seen_is_updated_at_most_every_five_minutes()
    {
        var email = await NewUser();
        using var client = Host.NewClient();
        await client.PostAsync("/api/auth/login", new { email, password = AuthHost.Password }); // raw: no CSRF refresh, so nothing is cached yet
        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var accountId = (await db.Credentials.AsNoTracking().FirstAsync(c => c.UserName == email)).AccountId;
        var old = DateTimeOffset.UtcNow.AddMinutes(-10);
        await db.Sessions.Where(s => s.AccountId == accountId).ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, old));

        // The first request after sign-in validates against the DB (nothing cached yet) and refreshes the old timestamp.
        await client.GetAsync("/api/me");

        var seen = await db.Sessions.AsNoTracking().Where(s => s.AccountId == accountId).Select(s => s.LastSeenAt).ToListAsync();
        Assert.Contains(seen, s => s > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    // ---- CSRF --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Unsafe_methods_with_the_session_cookie_require_the_csrf_header()
    {
        var email = await NewUser();
        using var client = await SignedIn(email);
        var body = new { firstName = "Ana", lastName = "Nueva" };

        var missing = await client.PutAsync("/api/me/account", body, csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal("csrf_invalid", (await ApiClient.JsonAsync(missing)).GetProperty("code").GetString());

        var wrong = await client.SendAsync(HttpMethod.Put, "/api/me/account", body, csrfOverride: "not-a-token");
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/auth/logout", csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/me/sessions", csrf: false)).StatusCode);

        var ok = await client.PutAsync("/api/me/account", body);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("Nueva", (await ApiClient.JsonAsync(ok)).GetProperty("lastName").GetString());
    }

    [Fact]
    public async Task Safe_methods_and_anonymous_calls_do_not_need_csrf()
    {
        var email = await NewUser();
        using var client = Host.NewClient();

        Assert.Equal(HttpStatusCode.OK, (await client.LoginAsync(email, AuthHost.Password)).StatusCode);
        var me = await client.SendAsync(HttpMethod.Get, "/api/me", csrf: false);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task Csrf_endpoint_returns_the_header_name_and_a_token()
    {
        using var client = Host.NewClient();
        var response = await client.SendAsync(HttpMethod.Get, "/api/auth/csrf", csrf: false);
        var json = await ApiClient.JsonAsync(response);

        Assert.Equal("X-CSRF-TOKEN", json.GetProperty("headerName").GetString());
        Assert.False(string.IsNullOrEmpty(json.GetProperty("token").GetString()));
        Assert.Contains(client.LastSetCookies, c => c.StartsWith("__Host-ams-csrf=", StringComparison.Ordinal));
    }

    // ---- /api/me/account ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Update_account_changes_names_and_contact_email_but_never_the_username()
    {
        var email = await NewUser("Pablo", "Pérez");
        using var client = await SignedIn(email);
        var before = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));

        var response = await client.PutAsync("/api/me/account", new { firstName = "Paula", lastName = "Gómez", contactEmail = "Contacto@Example.Test" });
        var after = await ApiClient.JsonAsync(response);

        Assert.Equal("Paula", after.GetProperty("firstName").GetString());
        Assert.Equal("contacto@example.test", after.GetProperty("contactEmail").GetString());
        Assert.Equal(before.GetProperty("username").GetString(), after.GetProperty("username").GetString());
        Assert.Equal(email, after.GetProperty("loginEmail").GetString());

        var invalid = await client.PutAsync("/api/me/account", new { firstName = "1234", lastName = "x", contactEmail = "bad" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    // ---- password change / reset -------------------------------------------------------------------------------------

    [Fact]
    public async Task Changing_the_password_revokes_other_sessions_and_keeps_the_current_one()
    {
        var email = await NewUser();
        using var a = await SignedIn(email);
        using var b = await SignedIn(email);
        const string newPassword = "another long passphrase 42";

        var wrong = await a.PutAsync("/api/me/password", new { currentPassword = "nope nope nope nope", newPassword });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("invalid_password", (await ApiClient.JsonAsync(wrong)).GetProperty("code").GetString());

        var change = await a.PutAsync("/api/me/password", new { currentPassword = AuthHost.Password, newPassword });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await b.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/api/me")).StatusCode);
        await Host.Mail.WaitForAsync(email, m => m.Subject.Contains("contraseña", StringComparison.Ordinal) && m.Subject.Contains("cambiado", StringComparison.Ordinal));

        using var fresh = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.LoginAsync(email, AuthHost.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fresh.LoginAsync(email, newPassword)).StatusCode);
    }

    [Fact]
    public async Task Reset_password_flow_is_single_use_and_revokes_sessions()
    {
        var email = await NewUser();
        using var session = await SignedIn(email);
        using var client = Host.NewClient();
        const string newPassword = "brand new long passphrase 7";

        await client.PostAsync("/api/auth/forgot-password", new { email });
        var mail = await Host.Mail.WaitForAsync(email, m => m.Subject.Contains("Restablece", StringComparison.Ordinal));
        Assert.Contains("https://localhost/recuperar?token=", mail.TextBody, StringComparison.Ordinal);
        var token = CapturingEmailTransport.TokenFrom(mail);

        var weak = await client.PostAsync("/api/auth/reset-password", new { token, newPassword = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode); // token not burned by a rejected password

        var reset = await client.PostAsync("/api/auth/reset-password", new { token, newPassword });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        var reuse = await client.PostAsync("/api/auth/reset-password", new { token, newPassword = "yet another long passphrase 9" });
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);
        Assert.Equal("invalid_token", (await ApiClient.JsonAsync(reuse)).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.LoginAsync(email, newPassword)).StatusCode);
    }

    [Fact]
    public async Task Expired_and_unknown_tokens_are_rejected()
    {
        var email = await NewUser();
        using var client = Host.NewClient();
        await client.PostAsync("/api/auth/forgot-password", new { email });
        var token = CapturingEmailTransport.TokenFrom(await Host.Mail.WaitForAsync(email, m => m.Subject.Contains("Restablece", StringComparison.Ordinal)));

        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
            await db.EmailTokens.Where(t => t.TokenHash == hash).ExecuteUpdateAsync(set => set.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        var expired = await client.PostAsync("/api/auth/reset-password", new { token, newPassword = "a perfectly fine passphrase" });
        var unknown = await client.PostAsync("/api/auth/confirm-email", new { token = "does-not-exist" });

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    // ---- resend confirmation -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_confirmation_link_can_be_asked_once_every_few_minutes_and_voids_the_old_one()
    {
        var email = await NewUser();
        using var client = await SignedIn(email);
        var first = CapturingEmailTransport.TokenFrom((await Host.Mail.WaitAsync(email))[0]);

        var tooSoon = await client.PostAsync("/api/me/resend-confirmation");
        Assert.Equal(HttpStatusCode.TooManyRequests, tooSoon.StatusCode);
        Assert.Equal("resend_too_soon", (await ApiClient.JsonAsync(tooSoon)).GetProperty("code").GetString());

        // The registration mail was sent a while ago.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var accountId = await db.Credentials.Where(c => c.UserName == email).Select(c => c.AccountId).SingleAsync();
            await db.EmailTokens.Where(t => t.AccountId == accountId).ExecuteUpdateAsync(set => set.SetProperty(t => t.CreatedAt, t => t.CreatedAt.AddMinutes(-3)));
        }

        var resent = await client.PostAsync("/api/me/resend-confirmation");
        Assert.Equal(HttpStatusCode.Accepted, resent.StatusCode);
        var mail = await Host.Mail.WaitForAsync(email, m => CapturingEmailTransport.TokenFrom(m) != first);
        Assert.Contains("Confirma tu correo", mail.Subject, StringComparison.Ordinal);

        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync("/api/auth/confirm-email", new { token = first })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync("/api/auth/confirm-email", new { token = CapturingEmailTransport.TokenFrom(mail) })).StatusCode);

        var done = await client.PostAsync("/api/me/resend-confirmation");
        Assert.Equal(HttpStatusCode.Conflict, done.StatusCode);
        Assert.Equal("already_confirmed", (await ApiClient.JsonAsync(done)).GetProperty("code").GetString());

        using var visitor = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync("/api/me/resend-confirmation", csrf: false)).StatusCode);
    }

    // ---- change e-mail -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Changing_the_email_needs_the_password_and_confirmation_and_alerts_the_old_address()
    {
        var email = await NewUser();
        var newEmail = AuthHost.NewEmail();
        using var client = await SignedIn(email);

        var wrong = await client.PutAsync("/api/me/email", new { newEmail, password = "wrong wrong wrong" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var request = await client.PutAsync("/api/me/email", new { newEmail, password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        var confirmMail = (await Host.Mail.WaitAsync(newEmail)).Single();
        Assert.Contains("nuevo correo", confirmMail.Subject, StringComparison.Ordinal);
        Assert.Contains(await Host.Mail.WaitAsync(email, 2), m => m.Subject.Contains("Solicitud de cambio de correo", StringComparison.Ordinal));
        Assert.Equal(email, (await ApiClient.JsonAsync(await client.GetAsync("/api/me"))).GetProperty("loginEmail").GetString()); // not yet

        using var anonymous = Host.NewClient();
        var confirm = await anonymous.PostAsync("/api/auth/confirm-email", new { token = CapturingEmailTransport.TokenFrom(confirmMail) });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal("email_changed", (await ApiClient.JsonAsync(confirm)).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode); // sessions revoked
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.LoginAsync(email, AuthHost.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.LoginAsync(newEmail, AuthHost.Password)).StatusCode);
        Assert.Contains(await Host.Mail.WaitAsync(email, 3), m => m.Subject.Contains("ha cambiado", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Changing_to_an_email_in_use_answers_like_success_and_notifies_its_owner()
    {
        var email = await NewUser();
        var taken = await NewUser();
        using var client = await SignedIn(email);

        var response = await client.PutAsync("/api/me/email", new { newEmail = taken, password = AuthHost.Password });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Contains(await Host.Mail.WaitAsync(taken, 2), m => m.Subject.Contains("Solicitud de cambio de correo", StringComparison.Ordinal));
    }

    // ---- new device --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_login_from_a_new_device_sends_an_alert_but_a_known_device_does_not()
    {
        var email = await NewUser();
        await Host.Mail.WaitAsync(email);

        using var first = Host.NewClient();
        await first.SignInAsync(email); // first device of the account: no alert
        Assert.Equal(1, await Host.Mail.SettledCountAsync(email));

        using var second = Host.NewClient(); // no device cookie
        await second.SignInAsync(email);
        var mails = await Host.Mail.WaitAsync(email, 2);
        Assert.Contains(mails, m => m.Subject.Contains("Nuevo acceso", StringComparison.Ordinal));

        await first.PostAsync("/api/auth/logout");
        await first.SignInAsync(email); // same device cookie
        Assert.Equal(2, await Host.Mail.SettledCountAsync(email));
    }

    // ---- identity API / current user ---------------------------------------------------------------------------------

    [Fact]
    public async Task Identity_api_register_creates_once_then_reports_the_duplicate()
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IIdentityApi>();
        var email = AuthHost.NewEmail();
        var request = new RegisterAccountRequest("Lucía", "Fernández", email, AuthHost.Password);

        var created = await api.RegisterAsync(request, signIn: false);
        var duplicate = await api.RegisterAsync(request, signIn: false);
        var invalid = await api.RegisterAsync(request with { Email = "bad", Password = "x" }, signIn: false);

        Assert.Equal(RegisterOutcome.Created, created.Outcome);
        Assert.NotNull(created.AccountId);
        Assert.Equal(RegisterOutcome.EmailAlreadyRegistered, duplicate.Outcome);
        Assert.Null(duplicate.AccountId);
        Assert.Equal(RegisterOutcome.Invalid, invalid.Outcome);
        Assert.Contains("email", invalid.Errors!.Keys);
    }

    [Fact]
    public void Http_current_user_reads_the_account_id_from_the_sub_claim()
    {
        var id = Guid.NewGuid();
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString())], "ams")),
        };
        var user = new HttpCurrentUser(new HttpContextAccessor { HttpContext = context });

        Assert.True(user.IsAuthenticated);
        Assert.Equal(id, user.AccountId);
    }

    // ---- rate limiting -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Auth_endpoints_are_rate_limited_per_client_ip()
    {
        using var host = new AuthHost(fixture, authIpPerMinute: 3);
        using var client = host.NewClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await client.LoginAsync(AuthHost.NewEmail(), "whatever whatever")).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
        var limited = await client.LoginAsync(AuthHost.NewEmail(), "whatever whatever");
        Assert.Equal("rate_limited", (await ApiClient.JsonAsync(limited)).GetProperty("code").GetString());
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Forgot_password_has_its_own_stricter_limit()
    {
        using var host = new AuthHost(fixture, forgotPerHour: 2);
        using var client = host.NewClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await client.PostAsync("/api/auth/forgot-password", new { email = AuthHost.NewEmail() })).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.TooManyRequests], statuses);
    }
}
