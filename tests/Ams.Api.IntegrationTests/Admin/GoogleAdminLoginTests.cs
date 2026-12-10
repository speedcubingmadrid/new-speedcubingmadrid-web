using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Web;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Google;
using Ams.Google.Testing;
using Ams.Identity.Admin;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>
/// Google admin sign-in end to end against a simulated Google: the real OIDC handler, a static discovery document, a token
/// endpoint answered by <see cref="FakeGoogleTokenEndpoint"/> (ID tokens signed with a test RSA key) and a fake directory.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class GoogleAdminLoginTests(ApiFixture fixture)
{
    private const string Domain = "speedcubingmadrid.org";
    private const string ClientId = "test-client.apps.googleusercontent.com";
    private const string BoardGroup = "juntadirectiva@speedcubingmadrid.org";
    private const string EditorGroup = "editores-web@speedcubingmadrid.org";
    private static readonly string[] BoardRole = ["board"];
    private static readonly string[] EditorRole = ["content_editor"];

    private sealed class Host : IDisposable
    {
        public required WebApplicationFactory<Program> Factory { get; init; }
        public required FakeTimeProvider Clock { get; init; }
        public required FakeGoogleDirectory Directory { get; init; }
        public required FakeGoogleTokenEndpoint Tokens { get; init; }

        public ApiClient NewClient() => new(Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
            AllowAutoRedirect = false,
        }));

        public void Dispose() => Factory.Dispose();
    }

    private Host Start()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var directory = new FakeGoogleDirectory();
        var tokens = new FakeGoogleTokenEndpoint();
        var factory = fixture.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Google:ClientId", ClientId);
            b.UseSetting("Google:ClientSecret", "test-secret");
            b.UseSetting("Google:ServiceAccountKeyPath", "/keys/not-used-by-the-fake.json");
            b.UseSetting("Identity:RateLimits:AuthIpPerMinute", "100000");
            b.ConfigureServices(s =>
            {
                s.RemoveOutboxDispatcher();
                s.AddSingleton<TimeProvider>(clock);
                s.RemoveAll<IGoogleDirectory>();
                s.AddSingleton<IGoogleDirectory>(directory);
                s.Configure<OpenIdConnectOptions>(GoogleAdminLogin.Scheme, o =>
                {
                    var configuration = new OpenIdConnectConfiguration
                    {
                        Issuer = FakeGoogleTokenEndpoint.Issuer,
                        AuthorizationEndpoint = "https://accounts.google.test/o/oauth2/v2/auth",
                        TokenEndpoint = "https://oauth2.google.test/token",
                    };
                    configuration.SigningKeys.Add(tokens.Key);
                    o.Configuration = configuration;
                    o.BackchannelHttpHandler = tokens;
                });
            });
        });
        return new Host { Factory = factory, Clock = clock, Directory = directory, Tokens = tokens };
    }

    private static string NewEmail(string prefix = "admin") => $"{prefix}{Guid.NewGuid():N}"[..20] + "@" + Domain;

    /// <summary>Starts the sign-in, lets "Google" answer with an ID token for <paramref name="email"/> and calls the callback.</summary>
    private static async Task<(HttpResponseMessage Callback, Uri Authorize)> GoogleSignInAsync(
        Host host, ApiClient client, string email, string? hd = Domain, string start = "/api/auth/admin-google?returnUrl=%2Fadmin%2Fpersonas", long? authTime = null)
    {
        var challenge = await client.GetAsync(start);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var authorize = challenge.Headers.Location!;
        var query = HttpUtility.ParseQueryString(authorize.Query);
        host.Tokens.Next = new IdTokenSpec(email, hd, query["nonce"]!, authTime);
        var callback = await client.GetAsync($"{GoogleAdminLogin.CallbackPath}?code=test-code&state={Uri.EscapeDataString(query["state"]!)}");
        return (callback, authorize);
    }

    private static async Task<HttpStatusCode> MeStatusAsync(ApiClient client) => (await client.GetAsync("/api/admin/me")).StatusCode;

    [Fact]
    public async Task The_methods_endpoint_offers_google_when_it_is_configured()
    {
        using var host = Start();
        using var client = host.NewClient();
        var methods = await ApiClient.JsonAsync(await client.GetAsync(GoogleAdminLogin.MethodsPath));
        Assert.True(methods.GetProperty("google").GetBoolean());
    }

    [Fact]
    public async Task The_start_endpoint_is_404_without_google_settings()
    {
        using var client = new ApiClient(fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false }));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(GoogleAdminLogin.StartPath)).StatusCode);
        var methods = await ApiClient.JsonAsync(await client.GetAsync(GoogleAdminLogin.MethodsPath));
        Assert.False(methods.GetProperty("google").GetBoolean());
    }

    [Fact]
    public async Task A_board_member_signs_in_with_pkce_and_lands_on_the_requested_panel_page()
    {
        using var host = Start();
        using var client = host.NewClient();
        var email = NewEmail();
        host.Directory.Add(BoardGroup, email);

        var (callback, authorize) = await GoogleSignInAsync(host, client, email);

        var query = HttpUtility.ParseQueryString(authorize.Query);
        Assert.Equal(ClientId, query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(Domain, query["hd"]);
        Assert.Equal("select_account", query["prompt"]);
        Assert.Equal("https://localhost/api/admin/auth/google/callback", query["redirect_uri"]);
        Assert.Contains("code_verifier=", host.Tokens.LastRequestBody, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/admin/personas", callback.Headers.Location!.OriginalString);
        Assert.Contains(client.LastSetCookies, c => c.StartsWith("__Host-ams-admin=", StringComparison.Ordinal) && c.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase));

        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/admin/me"));
        Assert.Equal(email, me.GetProperty("email").GetString());
        Assert.Equal(BoardRole, me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());
        Assert.Equal(1, await CountAuditAsync("action = 'admin.login' AND actor_email = @e AND data->>'method' = 'google'", ("e", email)));
    }

    [Fact]
    public async Task A_content_editor_gets_only_the_editor_role()
    {
        using var host = Start();
        using var client = host.NewClient();
        var email = NewEmail();
        host.Directory.Add(EditorGroup, email);

        await GoogleSignInAsync(host, client, email);

        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/admin/me"));
        Assert.Equal(EditorRole, me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/people")).StatusCode);
    }

    [Theory]
    [InlineData("nobody", Domain, "not_allowed")]
    [InlineData("outsider", "gmail.com", "wrong_domain")]
    [InlineData("personal", null, "wrong_domain")]
    public async Task Accounts_outside_the_groups_or_the_domain_are_refused(string who, string? hd, string error)
    {
        using var host = Start();
        using var client = host.NewClient();
        var email = hd == Domain ? NewEmail(who) : $"{who}{Guid.NewGuid():N}@gmail.com";
        if (error != "not_allowed")
        {
            host.Directory.Add(BoardGroup, email); // even a group member is refused when the account is not of the domain
        }

        var (callback, _) = await GoogleSignInAsync(host, client, email, hd);

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/admin/?login_error=" + error, callback.Headers.Location!.OriginalString);
        Assert.DoesNotContain(client.LastSetCookies, c => c.StartsWith("__Host-ams-admin=", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(client));
    }

    [Fact]
    public async Task Google_being_unreachable_refuses_the_sign_in()
    {
        using var host = Start();
        using var client = host.NewClient();
        host.Directory.Fail = true;

        var (callback, _) = await GoogleSignInAsync(host, client, NewEmail());

        Assert.Equal("/admin/?login_error=unavailable", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(client));
    }

    [Theory]
    [InlineData("https%3A%2F%2Fevil.example%2Fadmin%2F")]
    [InlineData("%2F%2Fevil.example%2Fadmin%2F")]
    [InlineData("%2Fadmin%2F%2F%2Fevil.example")]
    [InlineData("%2Fcuenta")]
    public async Task The_return_url_never_leaves_the_panel(string returnUrl)
    {
        using var host = Start();
        using var client = host.NewClient();
        var email = NewEmail();
        host.Directory.Add(BoardGroup, email);

        var (callback, _) = await GoogleSignInAsync(host, client, email, start: "/api/auth/admin-google?returnUrl=" + returnUrl);

        Assert.Equal("/admin/", callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Reauthentication_goes_through_google_with_max_age_0_and_unlocks_sensitive_actions()
    {
        using var host = Start();
        using var client = host.NewClient();
        var email = NewEmail();
        host.Directory.Add(BoardGroup, email);
        await GoogleSignInAsync(host, client, email);
        await AdminTestAuth.RefreshCsrfAsync(client);

        host.Clock.Advance(TimeSpan.FromMinutes(20));
        var export = new { format = "csv", columns = new[] { "lastName" }, q = Guid.NewGuid().ToString("N") };
        var stale = await client.PostAsync("/api/admin/members/export", export);
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);

        var reauth = await ApiClient.JsonAsync(await client.PostAsync("/api/admin/reauth"));
        var redirect = reauth.GetProperty("redirectUrl").GetString()!;
        Assert.StartsWith("/api/auth/admin-google?reauth=1&returnUrl=", redirect, StringComparison.Ordinal);

        var (callback, authorize) = await GoogleSignInAsync(host, client, email, start: redirect, authTime: host.Clock.GetUtcNow().ToUnixTimeSeconds());
        var query = HttpUtility.ParseQueryString(authorize.Query);
        Assert.Equal("0", query["max_age"]);
        Assert.Equal(email, query["login_hint"]);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.StartsWith("/admin/", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);

        await AdminTestAuth.RefreshCsrfAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/admin/members/export", export)).StatusCode);
        Assert.Equal(1, await CountAuditAsync("action = 'admin.login' AND actor_email = @e AND data->>'reauth' = 'true'", ("e", email)));
    }

    [Fact]
    public async Task Reauthentication_with_another_account_or_an_old_google_sign_in_is_refused()
    {
        using var host = Start();
        using var client = host.NewClient();
        var email = NewEmail();
        var other = NewEmail();
        host.Directory.Add(BoardGroup, email).Add(BoardGroup, other);
        await GoogleSignInAsync(host, client, email);
        var start = "/api/auth/admin-google?reauth=1&returnUrl=%2Fadmin%2F";

        var (otherAccount, _) = await GoogleSignInAsync(host, client, other, start: start);
        Assert.Equal("/admin/?login_error=reauth_mismatch", otherAccount.Headers.Location!.OriginalString);

        var (oldSignIn, _) = await GoogleSignInAsync(host, client, email, start: start, authTime: host.Clock.GetUtcNow().AddHours(-1).ToUnixTimeSeconds());
        Assert.Equal("/admin/?login_error=reauth_mismatch", oldSignIn.Headers.Location!.OriginalString);

        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/admin/me"));
        Assert.Equal(email, me.GetProperty("email").GetString());
    }

    /// <summary>Keeps the 30 min idle window alive while the clock moves past the hourly group re-check.</summary>
    private static async Task WalkPastTheRecheckAsync(Host host, ApiClient client)
    {
        foreach (var minutes in new[] { 25, 25, 15 })
        {
            host.Clock.Advance(TimeSpan.FromMinutes(minutes));
            if (minutes != 15)
            {
                Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(client));
            }
        }
    }

    [Fact]
    public async Task The_hourly_group_recheck_keeps_members_and_ends_the_session_of_removed_ones()
    {
        using var host = Start();
        using var kept = host.NewClient();
        using var removed = host.NewClient();
        var keptEmail = NewEmail();
        var removedEmail = NewEmail();
        host.Directory.Add(BoardGroup, keptEmail).Add(BoardGroup, removedEmail);
        await GoogleSignInAsync(host, kept, keptEmail);
        await GoogleSignInAsync(host, removed, removedEmail);

        host.Directory.Remove(BoardGroup, removedEmail);
        foreach (var minutes in new[] { 25, 25, 15 })
        {
            host.Clock.Advance(TimeSpan.FromMinutes(minutes));
            Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(kept));
            if (minutes != 15)
            {
                Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(removed)); // not re-checked before the hour
            }
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(removed));
        Assert.Equal(1, await CountAuditAsync("action = 'admin.access_revoked' AND actor_email = @e AND data->>'reason' = 'removed_from_groups'", ("e", removedEmail)));
    }

    [Fact]
    public async Task A_google_outage_keeps_the_session_during_the_grace_period_and_ends_it_after()
    {
        using var host = Start();
        using var client = host.NewClient();
        var email = NewEmail();
        host.Directory.Add(BoardGroup, email);
        await GoogleSignInAsync(host, client, email);

        host.Directory.Fail = true;
        await WalkPastTheRecheckAsync(host, client); // 65 min: re-check due, Google down
        Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(client));

        foreach (var minutes in new[] { 25, 25, 15 })
        {
            host.Clock.Advance(TimeSpan.FromMinutes(minutes));
            var status = await MeStatusAsync(client);
            if (minutes == 15)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, status); // 130 min since the last successful check
            }
            else
            {
                Assert.Equal(HttpStatusCode.OK, status);
            }
        }
    }

    private async Task<long> CountAuditAsync(string where, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM audit.audit_log WHERE " + where, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync())!;
    }
}

internal sealed record IdTokenSpec(string Email, string? HostedDomain, string Nonce, long? AuthTime);

/// <summary>Plays Google's token endpoint: answers the code exchange with an ID token built from <see cref="Next"/>.</summary>
internal sealed class FakeGoogleTokenEndpoint : HttpMessageHandler
{
    public const string Issuer = "https://accounts.google.com";

    private readonly RSA _rsa = RSA.Create(2048);

    public FakeGoogleTokenEndpoint() => Key = new RsaSecurityKey(_rsa) { KeyId = "test-key" };

    public RsaSecurityKey Key { get; }

    public IdTokenSpec? Next { get; set; }

    public string LastRequestBody { get; private set; } = string.Empty;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRequestBody = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var spec = Next ?? throw new InvalidOperationException("No ID token prepared.");
        var claims = new Dictionary<string, object>
        {
            ["sub"] = "google-" + spec.Email,
            ["email"] = spec.Email,
            ["email_verified"] = true,
            ["name"] = "Persona de prueba",
            ["nonce"] = spec.Nonce,
        };
        if (spec.HostedDomain is not null)
        {
            claims["hd"] = spec.HostedDomain;
        }

        if (spec.AuthTime is { } authTime)
        {
            claims["auth_time"] = authTime;
        }

        var idToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = "test-client.apps.googleusercontent.com",
            Claims = claims,
            IssuedAt = DateTime.UtcNow,
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.RsaSha256),
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new Dictionary<string, object> { ["access_token"] = "test-access", ["token_type"] = "Bearer", ["expires_in"] = 3600, ["id_token"] = idToken }),
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _rsa.Dispose();
        }

        base.Dispose(disposing);
    }
}
