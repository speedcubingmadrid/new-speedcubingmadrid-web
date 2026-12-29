using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Auth;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Security;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>Board-side account security actions on a person's file: reset two-step verification, unlock, close all sessions.</summary>
[Collection(ApiTestGroup.Name)]
public class AdminAccountSecurityTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private sealed record Member(string Email, Guid Id, string Username);

    private async Task<Member> NewMemberAsync(ApiClient admin)
    {
        var email = await Host.RegisteredEmailAsync();
        var list = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/people?q=" + Uri.EscapeDataString(email)));
        var item = list.GetProperty("items")[0];
        return new Member(email, item.GetProperty("accountId").GetGuid(), item.GetProperty("username").GetString()!);
    }

    private async Task<ApiClient> AdminAsync(string role = AdminAuth.RoleBoard)
    {
        var admin = Host.NewClient();
        await AdminTestAuth.SignInAsync(admin, role);
        return admin;
    }

    /// <summary>Turns 2FA on through the member API and returns the secret.</summary>
    private static async Task<string> EnableTwoFactorAsync(ApiClient member)
    {
        var setup = await member.PostAsync("/api/me/2fa/setup", new { password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var secret = (await ApiClient.JsonAsync(setup)).GetProperty("secret").GetString()!;
        var confirm = await member.PostAsync("/api/me/2fa/confirm", new { code = Totp.Compute(secret, Totp.StepOf(DateTimeOffset.UtcNow) - 1) });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        return secret;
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

        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private Task<string?> AuditRowAsync(string action, Guid id) => ScalarAsync(
        "SELECT data::text || '|' || coalesce(actor_email, '') FROM audit.audit_log WHERE action = @a AND entity = 'account' AND entity_id = @id ORDER BY id DESC LIMIT 1",
        ("a", action), ("id", id.ToString()));

    private static string Url(Member m, string tail) => $"/api/admin/people/{m.Id}/security/{tail}";

    private static async Task<JsonStateView> StateAsync(ApiClient admin, Member m) =>
        new(await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{m.Id}/security")));

    private readonly record struct JsonStateView(System.Text.Json.JsonElement Json)
    {
        public bool TwoFactor => Json.GetProperty("twoFactorEnabled").GetBoolean();

        public int Codes => Json.GetProperty("recoveryCodesRemaining").GetInt32();

        public bool Locked => Json.GetProperty("lockedOut").GetBoolean();

        public int Sessions => Json.GetProperty("sessionsActive").GetInt32();
    }

    [Fact]
    public async Task The_security_state_shows_2fa_recovery_codes_sessions_and_never_a_secret()
    {
        using var admin = await AdminAsync();
        var m = await NewMemberAsync(admin);
        using var member = Host.NewClient();
        await member.SignInAsync(m.Email);

        var before = await StateAsync(admin, m);
        Assert.False(before.TwoFactor);
        Assert.Equal(0, before.Codes);
        Assert.Equal(1, before.Sessions);
        Assert.False(before.Locked);

        var secret = await EnableTwoFactorAsync(member);
        var response = await admin.GetAsync($"/api/admin/people/{m.Id}/security");
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain("totp", text, StringComparison.OrdinalIgnoreCase);
        var after = await StateAsync(admin, m);
        Assert.True(after.TwoFactor);
        Assert.Equal(RecoveryCodes.Count, after.Codes);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/people/{Guid.NewGuid()}/security")).StatusCode);
    }

    [Fact]
    public async Task Resetting_2fa_clears_it_closes_sessions_mails_the_member_audits_and_the_member_logs_in_with_the_password_only()
    {
        using var admin = await AdminAsync();
        var m = await NewMemberAsync(admin);
        using var member = Host.NewClient();
        await member.SignInAsync(m.Email);
        var secret = await EnableTwoFactorAsync(member);

        var response = await admin.PostAsync(Url(m, "2fa-reset"), new { reason = "Verificada por videollamada", confirm = m.Username });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = new JsonStateView(await ApiClient.JsonAsync(response));
        Assert.False(state.TwoFactor);
        Assert.Equal(0, state.Codes);
        Assert.Equal(0, state.Sessions);

        // The member's old cookie is dead and the second step is gone.
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/me")).StatusCode);
        using var again = Host.NewClient();
        var login = await again.LoginAsync(m.Email, AuthHost.Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var json = await ApiClient.JsonAsync(login);
        Assert.NotEqual("2fa_required", json.TryGetProperty("status", out var s) ? s.GetString() : null);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/api/me")).StatusCode);
        Assert.False((await ApiClient.JsonAsync(await again.GetAsync("/api/me"))).GetProperty("twoFactorEnabled").GetBoolean());

        // Nothing left in the database.
        Assert.Equal("0", await ScalarAsync("SELECT count(*) FROM identity.recovery_codes WHERE account_id = @id", ("id", m.Id)));
        Assert.Equal("0", await ScalarAsync("SELECT count(*) FROM identity.credentials WHERE account_id = @id AND (totp_secret IS NOT NULL OR two_factor_enabled)", ("id", m.Id)));

        // Mail to the member: reason, contact line and the close-sessions link; the mail never carries the secret.
        var mail = await Host.Mail.WaitForAsync(m.Email, x => x.Subject.Contains("dos pasos desactivada", StringComparison.Ordinal));
        Assert.Contains("La junta ha desactivado la verificación en dos pasos", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("contacto@speedcubingmadrid.org", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("/cerrar-sesiones?token=", mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, mail.TextBody, StringComparison.Ordinal);

        // Audit row with the reason, the admin, and no e-mail, secret or code.
        var audit = await AuditRowAsync("identity.security.two_factor_reset", m.Id);
        Assert.NotNull(audit);
        Assert.Contains("Verificada por videollamada", audit, StringComparison.Ordinal);
        Assert.Contains("@example.test", audit.Split('|')[1], StringComparison.Ordinal);
        Assert.DoesNotContain(secret, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("@", audit.Split('|')[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    public async Task Resetting_2fa_needs_a_reason_and_changes_nothing_without_it(string? reason)
    {
        using var admin = await AdminAsync();
        var m = await NewMemberAsync(admin);
        using var member = Host.NewClient();
        await member.SignInAsync(m.Email);
        await EnableTwoFactorAsync(member);

        var response = await admin.PostAsync(Url(m, "2fa-reset"), new { reason, confirm = m.Username });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await StateAsync(admin, m)).TwoFactor);
        Assert.Null(await AuditRowAsync("identity.security.two_factor_reset", m.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("otro.usuario")]
    public async Task Resetting_2fa_needs_the_typed_username(string? confirm)
    {
        using var admin = await AdminAsync();
        var m = await NewMemberAsync(admin);
        using var member = Host.NewClient();
        await member.SignInAsync(m.Email);
        await EnableTwoFactorAsync(member);

        var response = await admin.PostAsync(Url(m, "2fa-reset"), new { reason = "Verificada", confirm });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await StateAsync(admin, m)).TwoFactor);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/me")).StatusCode); // sessions untouched
    }

    [Fact]
    public async Task Resetting_2fa_on_an_account_without_it_is_a_conflict()
    {
        using var admin = await AdminAsync();
        var m = await NewMemberAsync(admin);
        var response = await admin.PostAsync(Url(m, "2fa-reset"), new { reason = "Verificada", confirm = m.Username });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("two_factor_not_enabled", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_board_member_cannot_reset_the_2fa_of_their_own_account()
    {
        using var board = await AdminAsync();
        var m = await NewMemberAsync(board);

        // The dev login links the admin principal to the member account with the same e-mail.
        using var own = Host.NewClient();
        await AdminTestAuth.SignInAsync(own, email: m.Email);
        var response = await own.PostAsync(Url(m, "2fa-reset"), new { reason = "Verificada", confirm = m.Username });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("cannot_reset_self", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Unlock_clears_the_lockout_only_when_the_account_is_locked()
    {
        using var admin = await AdminAsync();
        var m = await NewMemberAsync(admin);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync(Url(m, "unlock"), new { reason = "Comprobado" })).StatusCode);

        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.Credentials.Where(c => c.AccountId == m.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.LockoutEnd, DateTimeOffset.UtcNow.AddMinutes(15)).SetProperty(c => c.AccessFailedCount, 5));
        }

        using var member = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.LoginAsync(m.Email, AuthHost.Password)).StatusCode);
        var locked = await StateAsync(admin, m);
        Assert.True(locked.Locked);
        Assert.False((await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{m.Id}/security"))).GetProperty("lockedUntil").ValueKind == System.Text.Json.JsonValueKind.Null);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(Url(m, "unlock"), new { reason = "" })).StatusCode);
        var response = await admin.PostAsync(Url(m, "unlock"), new { reason = "Comprobado por teléfono" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(new JsonStateView(await ApiClient.JsonAsync(response)).Locked);
        Assert.Equal("0", await ScalarAsync("SELECT access_failed_count::text FROM identity.credentials WHERE account_id = @id", ("id", m.Id)));
        Assert.Equal("true", await ScalarAsync("SELECT (lockout_end IS NULL)::text FROM identity.credentials WHERE account_id = @id", ("id", m.Id)));

        Assert.Equal(HttpStatusCode.OK, (await member.LoginAsync(m.Email, AuthHost.Password)).StatusCode);
        var audit = await AuditRowAsync("identity.security.account_unlocked", m.Id);
        Assert.NotNull(audit);
        Assert.Contains("Comprobado por teléfono", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Close_sessions_revokes_every_session_and_is_audited_and_keeps_the_password_and_2fa()
    {
        using var admin = await AdminAsync();
        var m = await NewMemberAsync(admin);
        using var first = Host.NewClient();
        await first.SignInAsync(m.Email);
        using var second = Host.NewClient();
        await second.SignInAsync(m.Email);
        Assert.Equal(2, (await StateAsync(admin, m)).Sessions);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(Url(m, "sessions/close"), new { })).StatusCode);
        var response = await admin.PostAsync(Url(m, "sessions/close"), new { reason = "Dispositivo perdido" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, new JsonStateView(await ApiClient.JsonAsync(response)).Sessions);

        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/me")).StatusCode);
        using var again = Host.NewClient();
        await again.SignInAsync(m.Email); // the password still works

        var audit = await AuditRowAsync("identity.security.sessions_closed", m.Id);
        Assert.NotNull(audit);
        Assert.Contains("Dispositivo perdido", audit, StringComparison.Ordinal);
        Assert.Contains("\"sessionsRevoked\": 2", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_board_can_use_the_actions_and_csrf_and_an_existing_person_are_required()
    {
        using var board = await AdminAsync();
        var m = await NewMemberAsync(board);
        using var editor = await AdminAsync(AdminAuth.RoleContentEditor);
        using var anonymous = Host.NewClient();

        foreach (var tail in new[] { "2fa-reset", "unlock", "sessions/close", "wca-unlink" })
        {
            var body = new { reason = "Comprobado", confirm = m.Username };
            var forbidden = await editor.PostAsync(Url(m, tail), body);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.DoesNotContain("reauth_required", await forbidden.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(Url(m, tail), body, csrf: false)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await board.PostAsync(Url(m, tail), body, csrf: false)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await board.PostAsync($"/api/admin/people/{Guid.NewGuid()}/security/{tail}", body)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync($"/api/admin/people/{m.Id}/security")).StatusCode);
    }

    [Fact]
    public async Task The_actions_need_a_recent_sign_in_and_work_after_reauth()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveOutboxDispatcher();
            s.AddSingleton<TimeProvider>(clock);
        }));
        using var admin = new ApiClient(factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false }));
        await AdminTestAuth.SignInAsync(admin);
        var m = await NewMemberAsync(admin);

        clock.Advance(TimeSpan.FromMinutes(16));
        foreach (var tail in new[] { "2fa-reset", "unlock", "sessions/close", "wca-unlink" })
        {
            var response = await admin.PostAsync(Url(m, tail), new { reason = "Comprobado", confirm = m.Username });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("reauth_required", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/admin/reauth")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync(Url(m, "sessions/close"), new { reason = "Comprobado" })).StatusCode);
        Assert.NotNull(await AuditRowAsync("identity.security.sessions_closed", m.Id));
    }
}
