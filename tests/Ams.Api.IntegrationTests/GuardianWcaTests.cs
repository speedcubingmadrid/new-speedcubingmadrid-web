using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Wca;
using Ams.Wca.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests;

/// <summary>Guardianships (phase 1b): a guardian links the WCA account of a child without own access.</summary>
[Collection(ApiTestGroup.Name)]
public class GuardianWcaTests(ApiFixture fixture)
{
    private static int _nextUserId = 960_000 + Random.Shared.Next(30_000);

    private WcaHost Host => WcaHost.Shared(fixture);

    private static int NewUserId() => Interlocked.Increment(ref _nextUserId);

    private static string NewWcaId() => "2026" + new string(Enumerable.Range(0, 4).Select(_ => (char)('A' + Random.Shared.Next(26))).ToArray()) + Random.Shared.Next(10, 99);

    private static string Location(HttpResponseMessage response) => response.Headers.Location!.OriginalString;

    private static string Query(string url, string name)
    {
        var query = url[(url.IndexOf('?', StringComparison.Ordinal) + 1)..];
        return Uri.UnescapeDataString(query.Split('&').Select(p => p.Split('=', 2)).First(p => p[0] == name)[1]);
    }

    private async Task<HttpResponseMessage> AuthorizeAsAsync(ApiClient client, string authorizeUrl, WcaPerson person)
    {
        var redirect = Query(authorizeUrl, "redirect_uri");
        var code = Host.OAuth.IssueCode(person, Query(authorizeUrl, "code_challenge"), redirect);
        return await client.GetAsync("/api/auth/wca/callback?code=" + Uri.EscapeDataString(code) + "&state=" + Uri.EscapeDataString(Query(authorizeUrl, "state")));
    }

    [Fact]
    public async Task A_guardian_links_the_wca_of_a_child_without_own_access()
    {
        var email = await Host.RegisteredEmailAsync();
        using var guardian = Host.NewClient();
        await guardian.SignInAsync(email);
        var created = await guardian.PostAsync("/api/me/wards", new { firstName = "Lucía", lastName = "García", birthDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-10) });
        var child = (await ApiClient.JsonAsync(created)).GetProperty("accountId").GetGuid();

        // Only while acting on the child.
        var own = await guardian.GetAsync("/api/me/ward-wca");
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Equal("not_acting", (await ApiClient.JsonAsync(own)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await guardian.PostAsync("/api/me/acting-as", new { accountId = child })).StatusCode);

        var status = await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/ward-wca"));
        Assert.True(status.GetProperty("canLink").GetBoolean());
        Assert.False(status.GetProperty("linked").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await guardian.PostAsync("/api/me/ward-wca/link", new { password = "not the password at all" })).StatusCode);

        var link = await guardian.PostAsync("/api/me/ward-wca/link", new { password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
        var person = new WcaPerson(NewUserId(), null, "Lucía García", "ES");
        var callback = await AuthorizeAsAsync(guardian, (await ApiClient.JsonAsync(link)).GetProperty("redirectUrl").GetString()!, person);
        Assert.Equal("/cuenta?tab=hijos&wca=confirm", Location(callback));
        Assert.Equal("Lucía García", (await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/ward-wca/link/pending"))).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await guardian.PostAsync("/api/me/ward-wca/link/confirm")).StatusCode);

        // Linked on the child; the guardian's own sign-in is untouched (still acting, own password still works).
        status = await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/ward-wca"));
        Assert.True(status.GetProperty("linked").GetBoolean());
        Assert.False(status.GetProperty("canLink").GetBoolean());
        Assert.Equal(child, (await ApiClient.JsonAsync(await guardian.GetAsync("/api/me"))).GetProperty("id").GetGuid());
        using var again = Host.NewClient();
        await again.SignInAsync(email);

        // The child cannot sign in with the WCA until it has own access.
        using var kid = Host.NewClient();
        var start = await kid.GetAsync("/api/auth/wca/start");
        Assert.Equal("/acceder?wca_error=wca_no_own_access", Location(await AuthorizeAsAsync(kid, Location(start), person)));

        // The nightly WCA ID check mails the guardian about the child.
        var wcaId = NewWcaId();
        Host.Wca.UserWcaIds[person.UserId] = wcaId;
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Ams.Identity.Contracts.IIdentityJobs>().CheckWcaIdsAsync(CancellationToken.None);
        }

        var mail = await Host.Mail.WaitForAsync(email, m => m.Subject == "Lucía ya tiene WCA ID");
        Assert.Contains(wcaId, mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_child_with_own_access_links_the_wca_itself()
    {
        var email = await Host.RegisteredEmailAsync();
        using var guardian = Host.NewClient();
        await guardian.SignInAsync(email);
        var created = await guardian.PostAsync("/api/me/wards", new { firstName = "Pablo", lastName = "García", birthDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-15) });
        var child = (await ApiClient.JsonAsync(created)).GetProperty("accountId").GetGuid();
        var childEmail = AuthHost.NewEmail();
        Assert.Equal(HttpStatusCode.NoContent, (await guardian.PostAsync($"/api/me/wards/{child}/access", new { email = childEmail })).StatusCode);
        var token = CapturingEmailTransport.TokenFrom(await Host.Mail.WaitForAsync(childEmail, m => m.Subject == "Crea tu contraseña de AMS"));
        using var kid = Host.NewClient();
        await kid.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await kid.PostAsync("/api/auth/ward-access", new { token, password = "una contraseña larga de Pablo" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await guardian.PostAsync("/api/me/acting-as", new { accountId = child })).StatusCode);
        Assert.False((await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/ward-wca"))).GetProperty("canLink").GetBoolean());
        var refused = await guardian.PostAsync("/api/me/ward-wca/link", new { password = AuthHost.Password });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("has_own_access", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
    }
}
