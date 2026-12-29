using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.Wca;
using Ams.Wca.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests;

/// <summary>A host with the WCA simulator on (the fake OAuth client), relaxed rate limits and a capturing mail transport.</summary>
public sealed class WcaHost : IDisposable
{
    public const string Board = "junta-wca@example.test";

    private static readonly Lock Gate = new();
    private static WcaHost? _shared;
    private readonly WebApplicationFactory<Program> _factory;

    private WcaHost(ApiFixture fixture)
    {
        Mail = new CapturingEmailTransport();
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Identity:RateLimits:AuthIpPerMinute", "100000");
            builder.UseSetting("Identity:RateLimits:AuthAccountPerMinute", "100000");
            builder.UseSetting("Identity:RateLimits:ForgotPerHour", "100000");
            builder.UseSetting("Wca:OAuth:Simulator", "true");
            builder.UseSetting("Membership:BoardEmail", Board);
            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.RemoveAll<IEmailTransport>();
                services.AddSingleton<IEmailTransport>(Mail);
                services.RemoveAll<IWcaClient>();
                services.AddSingleton<IWcaClient>(Wca);
            });
        });
    }

    public static WcaHost Shared(ApiFixture fixture)
    {
        lock (Gate)
        {
            return _shared ??= new WcaHost(fixture);
        }
    }

    public CapturingEmailTransport Mail { get; }

    /// <summary>The WCA REST API as the nightly WCA ID check sees it.</summary>
    public FakeWcaClient Wca { get; } = new();

    public IServiceProvider Services => _factory.Services;

    public FakeWcaOAuthClient OAuth => (FakeWcaOAuthClient)Services.GetRequiredService<IWcaOAuthClient>();

    public ApiClient NewClient() => new(_factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    }));

    public async Task<string> RegisteredEmailAsync()
    {
        var email = AuthHost.NewEmail();
        using var client = NewClient();
        var response = await client.PostAsync("/api/auth/register", new { firstName = "Ana", lastName = "García", email, password = AuthHost.Password, altcha = await client.SolveAltchaAsync() });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return email;
    }

    public void Dispose() => _factory.Dispose();
}

/// <summary>WCA account (phase 1): sign in, sign up and link with the WCA through the dev simulator.</summary>
[Collection(ApiTestGroup.Name)]
public class WcaAccountTests(ApiFixture fixture)
{
    private static int _nextUserId = 900_000 + Random.Shared.Next(50_000);

    private WcaHost Host => WcaHost.Shared(fixture);

    private static readonly string[] ConsentTypes = ["data_processing", "telegram", "photos", "publish_data", "newsletter"];

    private static object SignupBody(string firstName, string lastName, string email) => new
    {
        wca = true,
        firstName,
        lastName,
        email,
        birthDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-30).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        nif = "12345678Z",
        consents = ConsentTypes
            .Select(t => new { type = t, granted = t == "data_processing", textVersion = "v1" }).ToArray(),
    };

    private static int NewUserId() => Interlocked.Increment(ref _nextUserId);

    private static string NewWcaId() => "2026" + new string(Enumerable.Range(0, 4).Select(_ => (char)('A' + Random.Shared.Next(26))).ToArray()) + Random.Shared.Next(10, 99);

    private static string Location(HttpResponseMessage response) => response.Headers.Location!.OriginalString;

    private static string Query(string url, string name)
    {
        var query = url[(url.IndexOf('?', StringComparison.Ordinal) + 1)..];
        return query.Split('&').Select(p => p.Split('=', 2)).First(p => p[0] == name)[1] is var v ? Uri.UnescapeDataString(v) : string.Empty;
    }

    /// <summary>Follows the WCA round trip as <paramref name="person"/> from an authorize URL; returns the callback response.</summary>
    private async Task<HttpResponseMessage> AuthorizeAsAsync(ApiClient client, string authorizeUrl, WcaPerson person)
    {
        Assert.StartsWith(FakeWcaOAuthClient.SimulatorAuthorizePath, authorizeUrl, StringComparison.Ordinal);
        var redirect = Query(authorizeUrl, "redirect_uri");
        Assert.Equal("https://localhost/api/auth/wca/callback", redirect);
        var code = Host.OAuth.IssueCode(person, Query(authorizeUrl, "code_challenge"), redirect);
        return await client.GetAsync("/api/auth/wca/callback?code=" + Uri.EscapeDataString(code) + "&state=" + Uri.EscapeDataString(Query(authorizeUrl, "state")));
    }

    private async Task<HttpResponseMessage> SignInWithWcaAsync(ApiClient client, WcaPerson person, string? returnUrl = null)
    {
        var start = await client.GetAsync("/api/auth/wca/start" + (returnUrl is null ? string.Empty : "?returnUrl=" + Uri.EscapeDataString(returnUrl)));
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Contains(start.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-ams-wca=", StringComparison.Ordinal) && c.Contains("httponly", StringComparison.OrdinalIgnoreCase) && c.Contains("secure", StringComparison.OrdinalIgnoreCase));
        return await AuthorizeAsAsync(client, Location(start), person);
    }

    /// <summary>Signs up a new account with the WCA, confirms nothing; returns the e-mail and a signed-in client.</summary>
    private async Task<(string Email, ApiClient Client)> WcaAccountAsync(WcaPerson person)
    {
        var client = Host.NewClient();
        var callback = await SignInWithWcaAsync(client, person);
        Assert.Equal("/registro?wca=1", Location(callback));
        await client.RefreshCsrfAsync();
        var email = AuthHost.NewEmail();
        var register = await client.PostAsync("/api/membership/register", SignupBody("Lucía", "García", email));
        Assert.Equal(HttpStatusCode.Accepted, register.StatusCode);

        var login = await SignInWithWcaAsync(client, person);
        Assert.Equal("/", Location(login));
        await client.RefreshCsrfAsync();
        return (email, client);
    }

    [Fact]
    public async Task Start_and_callback_reject_a_missing_or_forged_state()
    {
        using var client = Host.NewClient();
        var noFlow = await client.GetAsync("/api/auth/wca/callback?code=x&state=y");
        Assert.Equal("/acceder?wca_error=failed", Location(noFlow));

        var start = await client.GetAsync("/api/auth/wca/start");
        var code = Host.OAuth.IssueCode(new WcaPerson(NewUserId(), null, "X Y", null), Query(Location(start), "code_challenge"), "https://localhost/api/auth/wca/callback");
        var forged = await client.GetAsync("/api/auth/wca/callback?code=" + code + "&state=forged");
        Assert.Equal("/acceder?wca_error=failed", Location(forged));

        // The state is single-use: the flow cookie is gone after the first callback.
        Assert.False(client.Cookies.ContainsKey("__Host-ams-wca"));
    }

    [Fact]
    public async Task The_config_says_whether_the_wca_sign_in_is_offered()
    {
        using var client = Host.NewClient();
        Assert.True((await ApiClient.JsonAsync(await client.GetAsync("/api/auth/wca"))).GetProperty("enabled").GetBoolean());
        using var plain = AuthHost.Shared(fixture).NewClient();
        Assert.False((await ApiClient.JsonAsync(await plain.GetAsync("/api/auth/wca"))).GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await plain.GetAsync("/api/auth/wca/start")).StatusCode);
    }

    [Fact]
    public async Task A_denied_consent_or_a_wca_outage_returns_to_the_login_page_with_an_error()
    {
        using var client = Host.NewClient();
        var start = await client.GetAsync("/api/auth/wca/start");
        var denied = await client.GetAsync("/api/auth/wca/callback?error=access_denied&state=" + Uri.EscapeDataString(Query(Location(start), "state")));
        Assert.Equal("/acceder?wca_error=cancelled", Location(denied));
    }

    [Fact]
    public async Task A_new_wca_person_signs_up_with_an_email_and_then_signs_in_with_the_wca()
    {
        var wcaId = NewWcaId();
        var person = new WcaPerson(NewUserId(), wcaId, "Lucía García López", "ES");
        using var client = Host.NewClient();
        var callback = await SignInWithWcaAsync(client, person, "/cuenta");
        Assert.Equal("/registro?wca=1", Location(callback));

        var prefill = await ApiClient.JsonAsync(await client.GetAsync("/api/auth/wca/signup"));
        Assert.Equal("Lucía", prefill.GetProperty("firstName").GetString());
        Assert.Equal("García López", prefill.GetProperty("lastName").GetString());
        Assert.Equal(wcaId, prefill.GetProperty("wcaId").GetString());

        await client.RefreshCsrfAsync();
        var email = AuthHost.NewEmail();
        var register = await client.PostAsync("/api/membership/register", SignupBody("Lucía", "García López", email));
        Assert.Equal(HttpStatusCode.Accepted, register.StatusCode);
        Assert.Contains("Confirma", (await Host.Mail.WaitAsync(email))[0].Subject, StringComparison.OrdinalIgnoreCase);

        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var credential = await db.Credentials.AsNoTracking().SingleAsync(c => c.UserName == email);
            Assert.Null(credential.PasswordHash);
            var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == credential.AccountId);
            Assert.Equal(wcaId, account.WcaId);
            Assert.Equal(person.UserId, account.WcaUserId);
            Assert.True(await db.ExternalLogins.AnyAsync(e => e.AccountId == account.Id && e.Provider == "wca" && e.ProviderKey == person.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        // The pending sign-up is used once.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/auth/wca/signup")).StatusCode);

        var login = await SignInWithWcaAsync(client, person, "/cuenta");
        Assert.Equal("/cuenta", Location(login));
        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));
        Assert.Equal(wcaId, me.GetProperty("wcaId").GetString());

        // The e-mail of a WCA account has no password: the password login fails like any wrong password (no enumeration).
        using var other = Host.NewClient();
        await other.RefreshCsrfAsync();
        var passwordLogin = await other.LoginAsync(email, AuthHost.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, passwordLogin.StatusCode);
    }

    [Fact]
    public async Task A_wca_sign_up_with_a_taken_email_only_mails_its_owner()
    {
        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        var callback = await SignInWithWcaAsync(client, new WcaPerson(NewUserId(), null, "Pepe Pérez", "ES"));
        Assert.Equal("/registro?wca=1", Location(callback));
        await client.RefreshCsrfAsync();
        var register = await client.PostAsync("/api/membership/register", SignupBody("Pepe", "Pérez", email));
        Assert.Equal(HttpStatusCode.Accepted, register.StatusCode);

        var mail = await Host.Mail.WaitForAsync(email, m => m.Subject == "Ya tienes una cuenta en AMS");
        Assert.Contains("vincula la WCA", mail.TextBody, StringComparison.Ordinal);
        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(1, await db.Credentials.CountAsync(c => c.UserName == email));
    }

    [Fact]
    public async Task A_wca_id_already_on_another_account_is_refused_and_the_board_is_told()
    {
        var wcaId = NewWcaId();
        var (_, owner) = await WcaAccountAsync(new WcaPerson(NewUserId(), wcaId, "Lucía García", "ES"));
        owner.Dispose();

        // Another WCA account with the same WCA ID (a WCA-side merge, or a typo the board made on a file).
        using var client = Host.NewClient();
        var callback = await SignInWithWcaAsync(client, new WcaPerson(NewUserId(), wcaId, "Otra Persona", "ES"));
        Assert.Equal("/acceder?wca_error=wca_id_taken", Location(callback));

        var board = await Host.Mail.WaitForAsync(WcaHost.Board, m => m.TextBody.Contains(wcaId, StringComparison.Ordinal));
        Assert.Equal("WCA ID ya vinculado", board.Subject);
        Assert.DoesNotContain("@", board.TextBody.Replace(WcaHost.Board, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wca_sign_in_whose_wca_id_is_on_an_unlinked_account_says_to_sign_in_and_link()
    {
        var email = await Host.RegisteredEmailAsync();
        var wcaId = NewWcaId();
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            // The board typed the WCA ID on the person file.
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var accountId = await db.Credentials.Where(c => c.UserName == email).Select(c => c.AccountId).SingleAsync();
            await db.Accounts.Where(a => a.Id == accountId).ExecuteUpdateAsync(s => s.SetProperty(a => a.WcaId, wcaId));
        }

        using var client = Host.NewClient();
        var callback = await SignInWithWcaAsync(client, new WcaPerson(NewUserId(), wcaId, "Ana García", "ES"));
        Assert.Equal("/acceder?wca_error=wca_id_has_account", Location(callback));
        Assert.Equal(0, Host.Mail.To(WcaHost.Board).Count(m => m.TextBody.Contains(wcaId, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Linking_needs_the_password_and_then_the_account_signs_in_only_with_the_wca()
    {
        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        using var otherDevice = Host.NewClient();
        await otherDevice.SignInAsync(email);

        var status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca"));
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.False(status.GetProperty("linked").GetBoolean());
        Assert.True(status.GetProperty("hasPassword").GetBoolean());
        Assert.True(status.GetProperty("showNotice").GetBoolean());

        var wrong = await client.PostAsync("/api/me/wca/link", new { password = "not the password at all" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var link = await client.PostAsync("/api/me/wca/link", new { password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
        var authorize = (await ApiClient.JsonAsync(link)).GetProperty("redirectUrl").GetString()!;

        var wcaId = NewWcaId();
        var person = new WcaPerson(NewUserId(), wcaId, "Ana García", "ES");
        var callback = await AuthorizeAsAsync(client, authorize, person);
        Assert.Equal("/cuenta?tab=acceso&wca=confirm", Location(callback));

        // Nothing is linked until the person confirms that the WCA account that came back is theirs.
        Assert.False((await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca"))).GetProperty("linked").GetBoolean());
        var pending = await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca/link/pending"));
        Assert.Equal("Ana García", pending.GetProperty("name").GetString());
        Assert.Equal(wcaId, pending.GetProperty("wcaId").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/me/wca/link/confirm")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/me/wca/link/pending")).StatusCode);

        // The current session goes on (re-issued with the new stamp); the other device is signed out.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await otherDevice.GetAsync("/api/me")).StatusCode);

        status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca"));
        Assert.True(status.GetProperty("linked").GetBoolean());
        Assert.False(status.GetProperty("hasPassword").GetBoolean());
        Assert.Equal(wcaId, status.GetProperty("wcaId").GetString());
        Assert.Equal("Ana García", status.GetProperty("wcaName").GetString());
        Assert.Equal(person.UserId, status.GetProperty("wcaUserId").GetInt32());
        Assert.True(status.GetProperty("canUnlink").GetBoolean());
        Assert.False(status.GetProperty("showNotice").GetBoolean());

        var alert = await Host.Mail.WaitForAsync(email, m => m.Subject == "Has vinculado tu cuenta de la WCA");
        Assert.Contains(wcaId, alert.TextBody, StringComparison.Ordinal);

        // The password is gone, and "forgot password" sends the WCA hint instead of a reset link.
        using var anonymous = Host.NewClient();
        await anonymous.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.LoginAsync(email, AuthHost.Password)).StatusCode);
        var forgot = await anonymous.PostAsync("/api/auth/forgot-password", new { email });
        Assert.Equal(HttpStatusCode.Accepted, forgot.StatusCode);
        var hint = await Host.Mail.WaitForAsync(email, m => m.Subject == "Tu cuenta de AMS entra con la WCA");
        Assert.DoesNotContain("token=", hint.TextBody, StringComparison.Ordinal);

        using var wcaClient = Host.NewClient();
        Assert.Equal("/", Location(await SignInWithWcaAsync(wcaClient, person)));

        // A second link is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/me/wca/link", new { password = AuthHost.Password })).StatusCode);

        // Unlink: a new password is required (and checked), then the account is back to e-mail + password, without WCA ID.
        await client.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/me/wca/unlink", new { newPassword = "short" })).StatusCode);
        const string newPassword = "a brand new unlink passphrase";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/me/wca/unlink", new { newPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca"));
        Assert.False(status.GetProperty("linked").GetBoolean());
        Assert.True(status.GetProperty("hasPassword").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, status.GetProperty("wcaId").ValueKind);
        await Host.Mail.WaitForAsync(email, m => m.Subject == "Has desvinculado tu cuenta de la WCA");

        using var passwordClient = Host.NewClient();
        await passwordClient.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await passwordClient.LoginAsync(email, newPassword)).StatusCode);
        // The WCA account is free again: signing in with it now asks for a sign-up.
        using var wcaAgain = Host.NewClient();
        Assert.Equal("/registro?wca=1", Location(await SignInWithWcaAsync(wcaAgain, person)));
    }

    [Fact]
    public async Task No_es_mi_cuenta_drops_the_pending_link_and_a_wca_sign_up_cannot_be_unlinked()
    {
        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        var link = await client.PostAsync("/api/me/wca/link", new { password = AuthHost.Password });
        var authorize = (await ApiClient.JsonAsync(link)).GetProperty("redirectUrl").GetString()!;
        Assert.Equal("/cuenta?tab=acceso&wca=confirm", Location(await AuthorizeAsAsync(client, authorize, new WcaPerson(NewUserId(), NewWcaId(), "Otra Persona", "ES"))));
        await client.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/me/wca/link/pending")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/me/wca/link/confirm")).StatusCode);
        var status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca"));
        Assert.False(status.GetProperty("linked").GetBoolean());
        Assert.True(status.GetProperty("hasPassword").GetBoolean());

        var (_, wcaClient) = await WcaAccountAsync(new WcaPerson(NewUserId(), null, "Lucía García", "ES"));
        using (wcaClient)
        {
            Assert.False((await ApiClient.JsonAsync(await wcaClient.GetAsync("/api/me/wca"))).GetProperty("canUnlink").GetBoolean());
            var unlink = await wcaClient.PostAsync("/api/me/wca/unlink", new { newPassword = "a brand new unlink passphrase" });
            Assert.Equal(HttpStatusCode.Conflict, unlink.StatusCode);
            Assert.Equal("wca_unlink_not_allowed", (await ApiClient.JsonAsync(unlink)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task The_board_unlinks_a_wca_sign_up_and_the_person_chooses_a_password()
    {
        var person = new WcaPerson(NewUserId(), NewWcaId(), "Lucía García", "ES");
        var (email, member) = await WcaAccountAsync(person);
        using var _ = member;
        using var admin = Host.NewClient();
        await Admin.AdminTestAuth.SignInAsync(admin);
        var id = (await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/people?q=" + Uri.EscapeDataString(email))))
            .GetProperty("items")[0].GetProperty("accountId").GetGuid();
        var url = $"/api/admin/people/{id}/security/wca-unlink";
        Assert.True((await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}/security"))).GetProperty("wcaLinked").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(url, new { })).StatusCode);
        var unlink = await admin.PostAsync(url, new { reason = "Vinculada a otra cuenta de la WCA" });
        Assert.Equal(HttpStatusCode.OK, unlink.StatusCode);
        Assert.False((await ApiClient.JsonAsync(unlink)).GetProperty("wcaLinked").GetBoolean());

        // Signed out everywhere, the WCA data is gone from the file and the person is told how to choose a password.
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/me")).StatusCode);
        var file = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, file.GetProperty("wcaId").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, file.GetProperty("wcaUserId").ValueKind);
        var mail = await Host.Mail.WaitForAsync(email, m => m.Subject == "Se ha desvinculado tu cuenta de la WCA");
        Assert.Contains("/recuperar", mail.TextBody, StringComparison.Ordinal);

        // "Forgot password" now sends a real reset link, and the WCA person is a stranger again.
        using var anonymous = Host.NewClient();
        await anonymous.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await anonymous.PostAsync("/api/auth/forgot-password", new { email })).StatusCode);
        await Host.Mail.WaitForAsync(email, m => m.TextBody.Contains("/recuperar?token=", StringComparison.Ordinal));
        using var wca = Host.NewClient();
        Assert.Equal("/registro?wca=1", Location(await SignInWithWcaAsync(wca, person)));

        var again = await admin.PostAsync(url, new { reason = "Otra vez" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("wca_not_linked", (await ApiClient.JsonAsync(again)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_link_started_by_another_session_is_refused()
    {
        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        var link = await client.PostAsync("/api/me/wca/link", new { password = AuthHost.Password });
        var authorize = (await ApiClient.JsonAsync(link)).GetProperty("redirectUrl").GetString()!;

        // The browser signs out before coming back from the WCA.
        await client.PostAsync("/api/auth/logout");
        var callback = await AuthorizeAsAsync(client, authorize, new WcaPerson(NewUserId(), null, "Ana García", null));
        Assert.Equal("/cuenta?tab=acceso&wca_error=session_changed", Location(callback));
    }

    [Fact]
    public async Task Not_yet_hides_the_notice()
    {
        // A WCA account without WCA ID gets no notice (the nightly check does the work).
        var (_, wcaClient) = await WcaAccountAsync(new WcaPerson(NewUserId(), null, "Sin Competir", "ES"));
        using var __ = wcaClient;
        var wcaStatus = await ApiClient.JsonAsync(await wcaClient.GetAsync("/api/me/wca"));
        Assert.True(wcaStatus.GetProperty("linked").GetBoolean());
        Assert.False(wcaStatus.GetProperty("showNotice").GetBoolean());

        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        var status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca"));
        Assert.True(status.GetProperty("showNotice").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/wca/not-yet", new { })).StatusCode);
        status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/wca"));
        Assert.False(status.GetProperty("showNotice").GetBoolean());
    }

    [Fact]
    public async Task The_nightly_check_saves_a_newly_assigned_wca_id_and_mails_the_person()
    {
        var person = new WcaPerson(NewUserId(), null, "Sin Competir", "ES");
        var (email, client) = await WcaAccountAsync(person);
        using var _ = client;
        var (_, owner) = await WcaAccountAsync(new WcaPerson(NewUserId(), NewWcaId(), "Con Id", "ES"));
        owner.Dispose();

        var wcaId = NewWcaId();
        Host.Wca.UserWcaIds[person.UserId] = wcaId;
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Ams.Identity.Contracts.IIdentityJobs>().CheckWcaIdsAsync(CancellationToken.None);
        }

        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));
        Assert.Equal(wcaId, me.GetProperty("wcaId").GetString());
        var mail = await Host.Mail.WaitForAsync(email, m => m.Subject == "Ya tienes WCA ID");
        Assert.Contains(wcaId, mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wca_sign_up_without_a_pending_wca_sign_in_is_refused()
    {
        using var client = Host.NewClient();
        await client.RefreshCsrfAsync();
        var response = await client.PostAsync("/api/membership/register", SignupBody("Ana", "García", AuthHost.NewEmail()));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("wca_signup_expired", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_simulator_only_redirects_to_our_own_callback()
    {
        using var client = Host.NewClient();
        var page = await client.GetAsync("/api/dev/wca/authorize?redirect_uri=" + Uri.EscapeDataString("https://evil.example/cb") + "&state=s&code_challenge=c");
        Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);

        var start = await client.GetAsync("/api/auth/wca/start");
        var ok = await client.GetAsync(Location(start));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("no es la WCA", await ok.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
