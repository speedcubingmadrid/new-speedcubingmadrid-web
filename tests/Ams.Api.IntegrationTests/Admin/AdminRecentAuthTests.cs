using Ams.Api.IntegrationTests.Infrastructure;
using System.Net;
using Ams.Identity.Admin;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>The <c>recent_auth</c> policy: sensitive endpoints need a sign-in younger than <c>AdminAuth:RecentAuthMinutes</c>.</summary>
[Collection(ApiTestGroup.Name)]
public class AdminRecentAuthTests(ApiFixture fixture)
{
    private static readonly string[] BirthDate = ["birthDate"];
    private static readonly string[] Nif = ["nif"];
    private static readonly string[] FirstName = ["firstName"];
    private static readonly string[] BothRoles = ["board", "content_editor"];
    private static readonly string[] BoardOnly = ["board"];

    private sealed record Session(WebApplicationFactory<Program> Factory, ApiClient Client, FakeTimeProvider Clock, Guid AccountId) : IDisposable
    {
        public void Dispose()
        {
            Client.Dispose();
            Factory.Dispose();
        }
    }

    private async Task<Session> StartAsync(int? recentAuthMinutes = null)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveOutboxDispatcher();
            s.AddSingleton<TimeProvider>(clock);
            if (recentAuthMinutes is { } minutes)
            {
                s.PostConfigure<AdminAuthOptions>(o => o.RecentAuthMinutes = minutes);
            }
        }));
        var client = new ApiClient(factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false }));

        // Sign in with the e-mail of a real member account so that "reveal my own record" has a target.
        var email = await AuthHost.Shared(fixture).RegisteredEmailAsync();
        await AdminTestAuth.SignInAsync(client, email: email);
        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/admin/me"));
        return new Session(factory, client, clock, me.GetProperty("accountId").GetGuid());
    }

    private static Task<HttpResponseMessage> RevealAsync(Session s) =>
        s.Client.PostAsync($"/api/admin/people/{s.AccountId}/reveal", new { fields = BirthDate, reason = "comprobación" });

    private static async Task AssertReauthRequiredAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("reauth_required", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_fresh_login_can_reveal_and_an_old_one_must_reauthenticate()
    {
        using var s = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await RevealAsync(s)).StatusCode);

        s.Clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(HttpStatusCode.OK, (await RevealAsync(s)).StatusCode);

        s.Clock.Advance(TimeSpan.FromMinutes(2)); // 16 minutes after the sign-in
        await AssertReauthRequiredAsync(await RevealAsync(s));
    }

    [Fact]
    public async Task Reauth_refreshes_the_time_and_keeps_the_csrf_token_valid()
    {
        using var s = await StartAsync();
        s.Clock.Advance(TimeSpan.FromMinutes(16));
        await AssertReauthRequiredAsync(await RevealAsync(s));

        var reauth = await s.Client.PostAsync("/api/admin/reauth");
        Assert.Equal(HttpStatusCode.OK, reauth.StatusCode);
        Assert.Equal("no-store", reauth.Headers.CacheControl?.ToString());
        var json = await ApiClient.JsonAsync(reauth);
        Assert.Equal("ok", json.GetProperty("status").GetString());
        Assert.Contains(s.Client.LastSetCookies, c => c.StartsWith(AdminAuth.CookieName + "=", StringComparison.Ordinal));

        // Same CSRF token as before the re-authentication.
        Assert.Equal(HttpStatusCode.OK, (await RevealAsync(s)).StatusCode);
        s.Clock.Advance(TimeSpan.FromMinutes(16));
        await AssertReauthRequiredAsync(await RevealAsync(s));
    }

    [Fact]
    public async Task The_window_comes_from_configuration()
    {
        using var s = await StartAsync(recentAuthMinutes: 1);
        s.Clock.Advance(TimeSpan.FromSeconds(50));
        Assert.Equal(HttpStatusCode.OK, (await RevealAsync(s)).StatusCode);
        s.Clock.Advance(TimeSpan.FromSeconds(20));
        await AssertReauthRequiredAsync(await RevealAsync(s));
    }

    [Fact]
    public async Task Reauth_does_not_extend_the_absolute_session_lifetime()
    {
        using var s = await StartAsync();
        // Walk the clock in steps shorter than the idle window so that only the absolute limit can end the session.
        var target = AdminSessionRules.Absolute - TimeSpan.FromMinutes(1);
        for (var elapsed = TimeSpan.Zero; elapsed + TimeSpan.FromMinutes(20) <= target; elapsed += TimeSpan.FromMinutes(20))
        {
            s.Clock.Advance(TimeSpan.FromMinutes(20));
            Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync("/api/admin/me")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await s.Client.PostAsync("/api/admin/reauth")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync("/api/admin/me")).StatusCode);

        s.Clock.Advance(TimeSpan.FromMinutes(21));
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Client.GetAsync("/api/admin/me")).StatusCode);
    }

    [Fact]
    public async Task Member_reveal_and_export_also_ask_for_reauthentication_when_the_login_is_old()
    {
        using var s = await StartAsync();
        s.Clock.Advance(TimeSpan.FromMinutes(16));
        await AssertReauthRequiredAsync(await s.Client.PostAsync($"/api/admin/members/{s.AccountId}/reveal", new { fields = Nif, reason = "prueba" }));
        await AssertReauthRequiredAsync(await s.Client.PostAsync("/api/admin/members/export", new { format = "csv", columns = FirstName, includeSensitive = false }));
    }

    [Fact]
    public async Task Changing_roles_needs_a_recent_sign_in_and_works_again_after_reauth()
    {
        using var s = await StartAsync();
        var roles = $"/api/admin/people/{s.AccountId}/roles";
        Assert.Equal(HttpStatusCode.OK, (await s.Client.PutAsync(roles, new { roles = BothRoles })).StatusCode);

        s.Clock.Advance(TimeSpan.FromMinutes(16));
        await AssertReauthRequiredAsync(await s.Client.PutAsync(roles, new { roles = BoardOnly }));
        // Nothing was changed by the refused call.
        var file = await ApiClient.JsonAsync(await s.Client.GetAsync($"/api/admin/people/{s.AccountId}"));
        Assert.Equal(2, file.GetProperty("roles").GetArrayLength());

        Assert.Equal(HttpStatusCode.OK, (await s.Client.PostAsync("/api/admin/reauth")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Client.PutAsync(roles, new { roles = BoardOnly })).StatusCode);
    }

    [Fact]
    public async Task A_content_editor_gets_a_plain_403_and_not_reauth_required()
    {
        using var client = AuthHost.Shared(fixture).NewClient();
        await AdminTestAuth.SignInAsync(client, AdminAuth.RoleContentEditor);
        var response = await client.PostAsync($"/api/admin/people/{Guid.NewGuid()}/reveal", new { fields = BirthDate, reason = "prueba" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("reauth_required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reauth_needs_the_admin_cookie_and_the_csrf_header()
    {
        using var anonymous = AuthHost.Shared(fixture).NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/admin/reauth", csrf: false)).StatusCode);

        using var client = AuthHost.Shared(fixture).NewClient();
        await AdminTestAuth.SignInAsync(client);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/admin/reauth", csrf: false)).StatusCode);
    }
}
