using System.Net;
using Ams.Wca;
using Ams.Wca.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Ams.Wca.Tests.TestSupport;

namespace Ams.Wca.Tests;

public class WcaOAuthTests
{
    private static (IWcaOAuthClient Client, ServiceProvider Provider, List<(HttpMethod Method, Uri Uri, string? Body, string? Auth)> Requests) Build(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var requests = new List<(HttpMethod, Uri, string?, string?)>();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Wca:OAuth:ClientId"] = "client-1",
            ["Wca:OAuth:ClientSecret"] = "secret-1",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWcaClient(configuration);
        services.AddWcaOAuth(configuration);
        services.AddHttpClient(WcaServiceCollectionExtensions.HttpClientName + ".OAuth")
            .ConfigurePrimaryHttpMessageHandler(() => new StubHandler((req, _) =>
            {
                lock (requests)
                {
                    requests.Add((req.Method, req.RequestUri!, req.Content?.ReadAsStringAsync().GetAwaiter().GetResult(), req.Headers.Authorization?.ToString()));
                }

                return respond(req);
            }));
        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IWcaOAuthClient>(), provider, requests);
    }

    [Fact]
    public async Task Authorize_url_asks_public_scope_with_state_and_pkce()
    {
        var (client, provider, _) = Build(_ => Json("{}"));
        await using var _p = provider;

        var url = new Uri(client.BuildAuthorizeUrl("https://new.example.org/api/auth/wca/callback", "st&ate", "chal"));

        Assert.Equal("https://www.worldcubeassociation.org/oauth/authorize", url.GetLeftPart(UriPartial.Path));
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("code", q["response_type"]);
        Assert.Equal("client-1", q["client_id"]);
        Assert.Equal("public", q["scope"]);
        Assert.Equal("st&ate", q["state"]);
        Assert.Equal("chal", q["code_challenge"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("https://new.example.org/api/auth/wca/callback", q["redirect_uri"]);
    }

    [Fact]
    public async Task Exchanges_the_code_then_reads_me()
    {
        var (client, provider, requests) = Build(req => req.RequestUri!.AbsolutePath switch
        {
            "/oauth/token" => Json("""{"access_token":"tok-123","token_type":"bearer","expires_in":7200,"scope":"public"}"""),
            "/api/v0/me" => Json("""{"me":{"id":42,"wca_id":"2015garc01","name":" Lucía García López ","country_iso2":"es","email":"never@kept.example","avatar":{"url":"x"}}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        await using var _p = provider;

        var person = await client.GetPersonAsync("code-1", "https://cb.example/cb", "verifier-1", CancellationToken.None);

        Assert.Equal(new WcaPerson(42, "2015GARC01", "Lucía García López", "ES"), person);
        Assert.Equal(HttpMethod.Post, requests[0].Method);
        var form = System.Web.HttpUtility.ParseQueryString(requests[0].Body!);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal("code-1", form["code"]);
        Assert.Equal("client-1", form["client_id"]);
        Assert.Equal("secret-1", form["client_secret"]);
        Assert.Equal("https://cb.example/cb", form["redirect_uri"]);
        Assert.Equal("verifier-1", form["code_verifier"]);
        Assert.Equal("Bearer tok-123", requests[1].Auth);
    }

    [Fact]
    public async Task Person_without_wca_id_has_null_id()
    {
        var (client, provider, _) = Build(req => req.RequestUri!.AbsolutePath == "/oauth/token"
            ? Json("""{"access_token":"t"}""")
            : Json("""{"me":{"id":7,"wca_id":null,"name":"Ana","country_iso2":null}}"""));
        await using var _p = provider;

        var person = await client.GetPersonAsync("c", "https://cb", "v", CancellationToken.None);

        Assert.Null(person.WcaId);
        Assert.Null(person.CountryIso2);
        Assert.Equal(7, person.UserId);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, null)]
    [InlineData(HttpStatusCode.OK, """{"token_type":"bearer"}""")]
    public async Task Refused_code_throws_without_the_secret_in_the_message(HttpStatusCode status, string? body)
    {
        var (client, provider, _) = Build(_ => Json(body ?? """{"error":"invalid_grant"}""", status));
        await using var _p = provider;

        var e = await Assert.ThrowsAsync<WcaOAuthException>(() => client.GetPersonAsync("c", "https://cb", "v", CancellationToken.None));

        Assert.DoesNotContain("secret-1", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Me_failure_throws()
    {
        var (client, provider, _) = Build(req => req.RequestUri!.AbsolutePath == "/oauth/token"
            ? Json("""{"access_token":"t"}""")
            : Json("{}", HttpStatusCode.Unauthorized));
        await using var _p = provider;

        await Assert.ThrowsAsync<WcaOAuthException>(() => client.GetPersonAsync("c", "https://cb", "v", CancellationToken.None));
    }

    [Theory]
    [InlineData("2015GARC01", "2015GARC01")]
    [InlineData(" 2015garc01 ", "2015GARC01")]
    [InlineData("2015GAR01", null)]
    [InlineData("15GARC0101", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalizes_wca_ids(string? input, string? expected) => Assert.Equal(expected, WcaJson.NormalizeWcaId(input));

    [Fact]
    public void Pkce_challenge_is_s256_of_the_verifier()
    {
        var pkce = WcaPkce.Create();
        var expected = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(pkce.Verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Equal(expected, pkce.Challenge);
        Assert.InRange(pkce.Verifier.Length, 43, 128);
    }

    [Fact]
    public async Task Fake_codes_are_one_time_and_bound_to_the_verifier()
    {
        var fake = new FakeWcaOAuthClient();
        var pkce = WcaPkce.Create();
        var person = new WcaPerson(1, null, "Ana", "ES");
        var code = fake.IssueCode(person, pkce.Challenge, "https://cb");

        await Assert.ThrowsAsync<WcaOAuthException>(() => fake.GetPersonAsync(code, "https://cb", "wrong", CancellationToken.None));
        var code2 = fake.IssueCode(person, pkce.Challenge, "https://cb");
        Assert.Equal(person, await fake.GetPersonAsync(code2, "https://cb", pkce.Verifier, CancellationToken.None));
        await Assert.ThrowsAsync<WcaOAuthException>(() => fake.GetPersonAsync(code2, "https://cb", pkce.Verifier, CancellationToken.None));
    }

    [Fact]
    public async Task User_lookup_reads_only_the_wca_id()
    {
        var handler = new StubHandler((req, _) => req.RequestUri!.AbsolutePath switch
        {
            "/api/v0/users/5" => Json("""{"user":{"id":5,"wca_id":"2020ABCD01","name":"X","email":"x@example.org"}}"""),
            "/api/v0/users/6" => Json("""{"user":{"id":6,"wca_id":null,"name":"Y"}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var (client, provider) = TestSupport.Build(handler);
        await using var _p = provider;

        Assert.Equal("2020ABCD01", await client.GetUserWcaIdAsync(5, CancellationToken.None));
        Assert.Null(await client.GetUserWcaIdAsync(6, CancellationToken.None));
        Assert.Null(await client.GetUserWcaIdAsync(9, CancellationToken.None));
    }
}
