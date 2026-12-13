using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Google.Tests;

/// <summary>
/// The hand-written Google calls: the RS256 assertion of the service account, the token cache, and how Directory answers map
/// to member / not member / failure. Google itself is replaced by <see cref="FakeGoogle"/>.
/// </summary>
public sealed class GoogleDirectoryTests : IDisposable
{
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly string _keyPath = Path.Combine(Path.GetTempPath(), $"ams-google-key-{Guid.NewGuid():N}.json");

    public GoogleDirectoryTests()
    {
        File.WriteAllText(_keyPath, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["client_email"] = "ams-web-sa@ams-web.iam.gserviceaccount.com",
            ["private_key_id"] = "kid-1",
            ["private_key"] = _rsa.ExportPkcs8PrivateKeyPem(),
            ["token_uri"] = "https://oauth2.googleapis.com/token",
        }));
    }

    public void Dispose()
    {
        File.Delete(_keyPath);
        _rsa.Dispose();
    }

    private sealed class FakeGoogle : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> TokenRequests { get; } = [];

        public HttpStatusCode DirectoryStatus { get; set; } = HttpStatusCode.OK;

        public bool IsMember { get; set; } = true;

        public HttpStatusCode GmailStatus { get; set; } = HttpStatusCode.OK;

        public List<(HttpRequestMessage Request, string Body)> GmailCalls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                TokenRequests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return Json(HttpStatusCode.OK, """{"access_token":"ya29.test","expires_in":3599,"token_type":"Bearer"}""");
            }

            if (request.RequestUri.Host == "gmail.googleapis.com")
            {
                GmailCalls.Add((request, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
                if (GmailStatus != HttpStatusCode.OK)
                {
                    return Json(GmailStatus, """{"error":{"code":0}}""");
                }

                var path = request.RequestUri.AbsolutePath;
                return path.EndsWith("/messages/send", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, """{"id":"sent-1"}""")
                    : path.EndsWith("/messages", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, """{"messages":[{"id":"m1","threadId":"t"},{"id":"m2","threadId":"t"}]}""")
                    : Json(HttpStatusCode.OK, """{"id":"m1","raw":"-_8-QQ"}""");
            }

            return DirectoryStatus == HttpStatusCode.OK
                ? Json(HttpStatusCode.OK, IsMember ? """{"isMember":true}""" : """{"isMember":false}""")
                : Json(DirectoryStatus, """{"error":{"code":0}}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private (IGoogleDirectory Directory, FakeGoogle Google, FakeTimeProvider Clock) Build()
    {
        var (provider, google, clock) = BuildProvider();
        return (provider.GetRequiredService<IGoogleDirectory>(), google, clock);
    }

    private (ServiceProvider Provider, FakeGoogle Google, FakeTimeProvider Clock) BuildProvider()
    {
        var google = new FakeGoogle();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Google:ServiceAccountKeyPath"] = _keyPath,
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddGoogleIntegration(configuration);
        services.Configure<HttpClientFactoryOptions>(ServiceAccountTokenSource.HttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = google));
        return (services.BuildServiceProvider(), google, clock);
    }

    [Fact]
    public async Task Membership_is_asked_as_the_admin_subject_with_a_signed_assertion()
    {
        var (directory, google, _) = Build();

        Assert.True(await directory.IsMemberAsync("juntadirectiva@speedcubingmadrid.org", "ana@speedcubingmadrid.org"));

        var form = System.Web.HttpUtility.ParseQueryString(google.TokenRequests.Single());
        Assert.Equal("urn:ietf:params:oauth:grant-type:jwt-bearer", form["grant_type"]);
        var parts = form["assertion"]!.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.True(_rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), FromBase64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        using var header = JsonDocument.Parse(FromBase64Url(parts[0]));
        Assert.Equal("RS256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("kid-1", header.RootElement.GetProperty("kid").GetString());
        using var claims = JsonDocument.Parse(FromBase64Url(parts[1]));
        Assert.Equal("ams-web-sa@ams-web.iam.gserviceaccount.com", claims.RootElement.GetProperty("iss").GetString());
        Assert.Equal("no-reply@speedcubingmadrid.org", claims.RootElement.GetProperty("sub").GetString());
        Assert.Equal("https://www.googleapis.com/auth/admin.directory.group.member.readonly", claims.RootElement.GetProperty("scope").GetString());
        Assert.Equal("https://oauth2.googleapis.com/token", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal(3600, claims.RootElement.GetProperty("exp").GetInt64() - claims.RootElement.GetProperty("iat").GetInt64());

        var call = google.Requests.Last();
        Assert.Equal(
            "https://admin.googleapis.com/admin/directory/v1/groups/juntadirectiva%40speedcubingmadrid.org/hasMember/ana%40speedcubingmadrid.org",
            call.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer ya29.test", call.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task The_token_is_reused_until_shortly_before_it_expires()
    {
        var (directory, google, clock) = Build();

        await directory.IsMemberAsync("g@speedcubingmadrid.org", "a@speedcubingmadrid.org");
        await directory.IsMemberAsync("g@speedcubingmadrid.org", "b@speedcubingmadrid.org");
        Assert.Single(google.TokenRequests);

        clock.Advance(TimeSpan.FromMinutes(56));
        await directory.IsMemberAsync("g@speedcubingmadrid.org", "a@speedcubingmadrid.org");
        Assert.Equal(2, google.TokenRequests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, false, false)]
    [InlineData(HttpStatusCode.NotFound, true, false)]
    [InlineData(HttpStatusCode.BadRequest, true, false)]
    public async Task Answers_map_to_member_or_not(HttpStatusCode status, bool isMember, bool expected)
    {
        var (directory, google, _) = Build();
        google.DirectoryStatus = status;
        google.IsMember = isMember;

        Assert.Equal(expected, await directory.IsMemberAsync("g@speedcubingmadrid.org", "x@gmail.com"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Other_answers_are_failures_not_a_no(HttpStatusCode status)
    {
        var (directory, google, _) = Build();
        google.DirectoryStatus = status;

        await Assert.ThrowsAsync<GoogleApiException>(() => directory.IsMemberAsync("g@speedcubingmadrid.org", "a@speedcubingmadrid.org"));
    }

    [Fact]
    public void A_missing_or_incomplete_key_file_is_a_clear_error()
    {
        Assert.Throws<GoogleApiException>(() => ServiceAccountTokenSource.LoadKey(null));
        Assert.Throws<GoogleApiException>(() => ServiceAccountTokenSource.LoadKey(_keyPath + ".missing"));

        var broken = _keyPath + ".broken.json";
        File.WriteAllText(broken, """{"type":"service_account","client_email":"x@y","private_key":"k","token_uri":"http://insecure"}""");
        try
        {
            Assert.Throws<GoogleApiException>(() => ServiceAccountTokenSource.LoadKey(broken));
        }
        finally
        {
            File.Delete(broken);
        }
    }

    [Fact]
    public async Task Gmail_send_posts_the_raw_message_base64url_as_the_sender_with_the_send_scope()
    {
        var (provider, google, _) = BuildProvider();
        var gmail = provider.GetRequiredService<IGmailClient>();
        var raw = Encoding.UTF8.GetBytes("Subject: ñ?>\r\n\r\nhola");

        await gmail.SendAsync("no-reply@speedcubingmadrid.org", raw);

        var (request, body) = Assert.Single(google.GmailCalls);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://gmail.googleapis.com/gmail/v1/users/me/messages/send", request.RequestUri!.AbsoluteUri);
        using var json = JsonDocument.Parse(body);
        var encoded = json.RootElement.GetProperty("raw").GetString()!;
        Assert.DoesNotContain('+', encoded);
        Assert.DoesNotContain('/', encoded);
        Assert.Equal(raw, FromBase64Url(encoded));

        var form = System.Web.HttpUtility.ParseQueryString(google.TokenRequests.Single());
        using var claims = JsonDocument.Parse(FromBase64Url(form["assertion"]!.Split('.')[1]));
        Assert.Equal("no-reply@speedcubingmadrid.org", claims.RootElement.GetProperty("sub").GetString());
        Assert.Equal("https://www.googleapis.com/auth/gmail.send", claims.RootElement.GetProperty("scope").GetString());
    }

    [Fact]
    public async Task Gmail_list_and_get_read_the_mailbox_with_the_readonly_scope()
    {
        var (provider, google, _) = BuildProvider();
        var gmail = provider.GetRequiredService<IGmailClient>();

        Assert.Equal(["m1", "m2"], await gmail.ListMessageIdsAsync("no-reply@speedcubingmadrid.org", "from:mailer-daemon newer_than:3d", 50));
        Assert.Equal(new byte[] { 0xFB, 0xFF, 0x3E, 0x41 }, await gmail.GetRawMessageAsync("no-reply@speedcubingmadrid.org", "m1")); // base64url -_8-QQ

        Assert.Contains("q=from%3Amailer-daemon%20newer_than%3A3d", google.GmailCalls[0].Request.RequestUri!.Query, StringComparison.Ordinal);
        Assert.Contains("maxResults=50", google.GmailCalls[0].Request.RequestUri!.Query, StringComparison.Ordinal);
        Assert.EndsWith("/messages/m1?format=raw", google.GmailCalls[1].Request.RequestUri!.PathAndQuery, StringComparison.Ordinal);
        Assert.Single(google.TokenRequests); // one token for both calls (same subject and scope)
    }

    [Fact]
    public async Task Gmail_errors_are_failures_without_the_answer_body()
    {
        var (provider, google, _) = BuildProvider();
        google.GmailStatus = HttpStatusCode.Forbidden;

        var error = await Assert.ThrowsAsync<GoogleApiException>(() => provider.GetRequiredService<IGmailClient>().SendAsync("no-reply@speedcubingmadrid.org", [1, 2, 3]));
        Assert.Equal("Gmail API answered 403 (send).", error.Message);
    }

    private static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '='));
    }
}
