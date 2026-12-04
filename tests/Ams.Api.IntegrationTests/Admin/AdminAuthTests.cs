using Ams.Api.IntegrationTests.Infrastructure;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ams.Identity.Admin;
using Ams.SharedKernel.Security;
using Hangfire;
using Hangfire.Dashboard;
using Hangfire.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Api.IntegrationTests.Admin;

[Collection(ApiTestGroup.Name)]
public class AdminAuthTests(ApiFixture fixture)
{
    private ApiClient NewClient() => AuthHost.Shared(fixture).NewClient();

    [Fact]
    public async Task Dev_login_signs_in_and_me_describes_the_admin()
    {
        using var client = NewClient();
        var page = await client.SendAsync(HttpMethod.Get, "/api/dev/admin-login", csrf: false);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());

        var email = await AdminTestAuth.SignInAsync(client, AdminAuth.RoleBoard);
        Assert.True(client.Cookies.ContainsKey(AdminAuth.CookieName));

        var me = await client.GetAsync("/api/admin/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("no-store", me.Headers.CacheControl?.ToString());
        var json = await ApiClient.JsonAsync(me);
        Assert.Equal(email, json.GetProperty("email").GetString());
        Assert.Equal("Admin de pruebas", json.GetProperty("name").GetString());
        Assert.Equal(["board"], json.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("accountId").ValueKind);
        Assert.True(json.GetProperty("idleExpiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Sign_in_response_sets_the_admin_cookie_with_the_required_flags_and_redirects_to_the_panel()
    {
        using var client = NewClient();
        var page = await client.SendAsync(HttpMethod.Get, "/api/dev/admin-login", csrf: false);
        var match = Regex.Match(await page.Content.ReadAsStringAsync(), "name=\"(?<n>[^\"]+)\" value=\"(?<v>[^\"]+)\"");
        var login = await client.SendAsync(
            HttpMethod.Post,
            "/api/dev/admin-login",
            csrf: false,
            content: new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [match.Groups["n"].Value] = WebUtility.HtmlDecode(match.Groups["v"].Value),
                ["email"] = "flags@example.test",
                ["name"] = "Flags",
                ["role"] = "board",
            }));

        Assert.Equal(HttpStatusCode.SeeOther, login.StatusCode);
        Assert.Equal("/admin/", login.Headers.Location?.ToString());
        var cookie = Assert.Single(client.LastSetCookies, c => c.StartsWith(AdminAuth.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Dev_login_rejects_a_post_without_the_antiforgery_token()
    {
        using var client = NewClient();
        var response = await client.SendAsync(
            HttpMethod.Post,
            "/api/dev/admin-login",
            csrf: false,
            content: new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = "a@example.test", ["name"] = "A", ["role"] = "board" }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(client.Cookies.ContainsKey(AdminAuth.CookieName));
    }

    [Fact]
    public async Task Dev_login_is_not_found_when_disabled()
    {
        // The fixture enables it through an environment variable, which wins over UseSetting: switch the option object off.
        using var off = fixture.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveOutboxDispatcher();
            s.PostConfigure<AdminAuthOptions>(o => o.DevLogin = false);
        }));
        using var http = off.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/dev/admin-login")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/dev/admin-login", new FormUrlEncodedContent([]))).StatusCode);
    }

    [Theory]
    [InlineData("Production", true, true)]
    [InlineData("Production", false, false)]
    [InlineData("Staging", true, false)]
    public void Dev_login_is_refused_at_startup_in_production(string mode, bool devLogin, bool refused)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["App:Mode"] = mode,
            ["AdminAuth:DevLogin"] = devLogin ? "true" : "false",
        }).Build();
        using var provider = new ServiceCollection().AddLogging().AddAdminAuth(configuration).BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<AdminAuthOptions>>();

        if (refused)
        {
            Assert.Throws<OptionsValidationException>(() => options.Value);
        }
        else
        {
            Assert.Equal(devLogin, options.Value.DevLogin);
        }
    }

    [Fact]
    public async Task Admin_api_requires_the_admin_cookie()
    {
        using var anonymous = NewClient();
        var response = await anonymous.GetAsync("/api/admin/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/people")).StatusCode);
    }

    [Fact]
    public async Task A_member_cookie_cannot_reach_the_admin_api()
    {
        var host = AuthHost.Shared(fixture);
        using var member = host.NewClient();
        await member.SignInAsync(await host.RegisteredEmailAsync());

        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/admin/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/admin/people")).StatusCode);
    }

    [Fact]
    public async Task The_admin_cookie_does_not_open_member_endpoints()
    {
        using var client = NewClient();
        await AdminTestAuth.SignInAsync(client);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Content_editor_reaches_me_but_not_board_endpoints()
    {
        using var client = NewClient();
        await AdminTestAuth.SignInAsync(client, AdminAuth.RoleContentEditor);

        var me = await client.GetAsync("/api/admin/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(["content_editor"], (await ApiClient.JsonAsync(me)).GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/people")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/admin/people/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Me_links_the_member_account_with_the_same_email()
    {
        var host = AuthHost.Shared(fixture);
        var email = await host.RegisteredEmailAsync();
        using var client = host.NewClient();
        await AdminTestAuth.SignInAsync(client, email: email);

        var json = await ApiClient.JsonAsync(await client.GetAsync("/api/admin/me"));
        Assert.True(json.GetProperty("accountId").TryGetGuid(out var id));
        Assert.NotEqual(Guid.Empty, id);
    }

    [Fact]
    public async Task Logout_clears_the_admin_session()
    {
        using var client = NewClient();
        await AdminTestAuth.SignInAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/admin/logout")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/me")).StatusCode);
    }

    [Fact]
    public async Task Admin_mutations_need_the_csrf_header()
    {
        using var client = NewClient();
        await AdminTestAuth.SignInAsync(client);
        var response = await client.PostAsync("/api/admin/logout", csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("csrf_invalid", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_generic_csrf_endpoint_issues_an_admin_token_when_only_the_admin_cookie_is_present()
    {
        using var client = NewClient();
        await AdminTestAuth.SignInAsync(client);
        await client.RefreshCsrfAsync(); // /api/auth/csrf, as the panel may do
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/admin/logout")).StatusCode);
    }

    [Fact]
    public async Task The_session_ends_after_the_absolute_lifetime_even_when_the_cookie_is_still_valid()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveOutboxDispatcher();
            s.AddSingleton<TimeProvider>(clock);
        }));
        using var client = new ApiClient(factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false }));
        await AdminTestAuth.SignInAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/admin/me")).StatusCode);

        clock.Advance(AdminSessionRules.Absolute + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/me")).StatusCode);
    }

    [Theory]
    [InlineData("board", true)]
    [InlineData("content_editor", false)]
    [InlineData(null, false)]
    public async Task Hangfire_dashboard_is_open_to_the_board_only(string? role, bool allowed)
    {
        var principal = role is null
            ? null
            : new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], AdminAuth.Scheme));
        using var services = new ServiceCollection().AddSingleton<IAuthenticationService>(new StubAuthentication(principal)).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var context = new AspNetCoreDashboardContext(new StubStorage(), new DashboardOptions(), http);

        Assert.Equal(allowed, await new Ams.Api.Hosting.BoardDashboardAuthorizationFilter().AuthorizeAsync(context));
    }

    private sealed class StubAuthentication(ClaimsPrincipal? principal) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(principal is null
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(principal, scheme ?? AdminAuth.Scheme)));

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }

    private sealed class StubStorage : JobStorage
    {
        public override IMonitoringApi GetMonitoringApi() => throw new NotSupportedException();

        public override IStorageConnection GetConnection() => throw new NotSupportedException();
    }
}
