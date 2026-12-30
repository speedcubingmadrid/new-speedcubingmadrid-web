using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Ams.Google.Tests;

/// <summary>The group-member writes of the members' Google Group sync: paging, scope, and how answers map.</summary>
public sealed class GoogleGroupMembersTests : IDisposable
{
    private const string Group = "notificaciones-socios@speedcubingmadrid.org";
    private const string MembersUrl = "https://admin.googleapis.com/admin/directory/v1/groups/notificaciones-socios%40speedcubingmadrid.org/members";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly string _keyPath = Path.Combine(Path.GetTempPath(), $"ams-google-key-{Guid.NewGuid():N}.json");

    public GoogleGroupMembersTests()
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
        public List<(HttpMethod Method, string Url, string Body)> Calls { get; } = [];

        public List<string> Scopes { get; } = [];

        public Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> Answer { get; set; } = _ => (HttpStatusCode.OK, "{}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                var form = System.Web.HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
                using var claims = JsonDocument.Parse(Base64Url(form["assertion"]!.Split('.')[1]));
                Scopes.Add(claims.RootElement.GetProperty("scope").GetString()!);
                return Json(HttpStatusCode.OK, """{"access_token":"ya29.test","expires_in":3599,"token_type":"Bearer"}""");
            }

            Calls.Add((request.Method, request.RequestUri.AbsoluteUri, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            var (status, body) = Answer(request);
            return Json(status, body);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private static byte[] Base64Url(string value)
        {
            var s = value.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '='));
        }
    }

    private ServiceProvider? Provider { get; set; }

    private (IGoogleGroupMembers Members, FakeGoogle Google) Build()
    {
        var google = new FakeGoogle();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Google:ServiceAccountKeyPath"] = _keyPath,
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddGoogleIntegration(configuration);
        services.Configure<HttpClientFactoryOptions>(ServiceAccountTokenSource.HttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = google));
        services.Configure<HttpClientFactoryOptions>(GoogleDrive.DriveHttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = google));
        Provider = services.BuildServiceProvider();
        return (Provider.GetRequiredService<IGoogleGroupMembers>(), google);
    }

    [Fact]
    public async Task Listing_follows_the_pages_with_the_write_scope()
    {
        var (members, google) = Build();
        google.Answer = r => r.RequestUri!.Query.Contains("pageToken=p2", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, """{"members":[{"email":"luis@x.es"}]}""")
            : (HttpStatusCode.OK, """{"members":[{"email":"Ana@X.es"},{"id":"no-email"}],"nextPageToken":"p2"}""");

        var list = await members.ListAsync(Group);

        Assert.Equal(["ana@x.es", "luis@x.es"], list);
        Assert.Equal(MembersUrl + "?maxResults=200", google.Calls[0].Url);
        Assert.Equal(MembersUrl + "?maxResults=200&pageToken=p2", google.Calls[1].Url);
        Assert.Equal("https://www.googleapis.com/auth/admin.directory.group.member", Assert.Single(google.Scopes));
    }

    [Fact]
    public async Task Adding_posts_a_plain_member_and_a_conflict_means_already_there()
    {
        var (members, google) = Build();

        Assert.True(await members.AddAsync(Group, "ana@x.es"));
        var call = Assert.Single(google.Calls);
        Assert.Equal((HttpMethod.Post, MembersUrl), (call.Method, call.Url));
        using var body = JsonDocument.Parse(call.Body);
        Assert.Equal("ana@x.es", body.RootElement.GetProperty("email").GetString());
        Assert.Equal("MEMBER", body.RootElement.GetProperty("role").GetString());

        google.Answer = _ => (HttpStatusCode.Conflict, """{"error":{"code":409}}""");
        Assert.False(await members.AddAsync(Group, "ana@x.es"));
    }

    [Fact]
    public async Task Removing_deletes_the_member_and_not_found_means_already_gone()
    {
        var (members, google) = Build();

        Assert.True(await members.RemoveAsync(Group, "ana@x.es"));
        Assert.Equal((HttpMethod.Delete, MembersUrl + "/ana%40x.es"), (google.Calls[0].Method, google.Calls[0].Url));

        google.Answer = _ => (HttpStatusCode.NotFound, """{"error":{"code":404}}""");
        Assert.False(await members.RemoveAsync(Group, "ana@x.es"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Other_answers_are_failures(HttpStatusCode status)
    {
        var (members, google) = Build();
        google.Answer = _ => (status, """{"error":{"code":0}}""");

        await Assert.ThrowsAsync<GoogleApiException>(() => members.ListAsync(Group));
        await Assert.ThrowsAsync<GoogleApiException>(() => members.AddAsync(Group, "ana@x.es"));
        await Assert.ThrowsAsync<GoogleApiException>(() => members.RemoveAsync(Group, "ana@x.es"));
    }
    [Fact]
    public async Task A_sheet_is_uploaded_to_the_shared_drive_folder_as_a_converted_workbook()
    {
        var (_, google) = Build();
        google.Answer = _ => (HttpStatusCode.OK, """{"id":"abc","webViewLink":"https://docs.google.com/spreadsheets/d/abc/edit"}""");
        var drive = Provider!.GetRequiredService<IGoogleDrive>();

        var file = await drive.CreateSpreadsheetAsync("folder-1", "Socios 2027-01-02 10.00", [1, 2, 3]);

        Assert.Equal(new DriveFile("abc", "https://docs.google.com/spreadsheets/d/abc/edit"), file);
        var call = Assert.Single(google.Calls);
        Assert.Equal("https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&supportsAllDrives=true&fields=id,webViewLink", call.Url);
        Assert.Contains("\"mimeType\":\"application/vnd.google-apps.spreadsheet\"", call.Body, StringComparison.Ordinal);
        Assert.Contains("\"parents\":[\"folder-1\"]", call.Body, StringComparison.Ordinal);
        Assert.Contains("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", call.Body, StringComparison.Ordinal);
        Assert.Equal("https://www.googleapis.com/auth/drive", Assert.Single(google.Scopes));

        google.Answer = _ => (HttpStatusCode.Forbidden, """{"error":{"code":403}}""");
        await Assert.ThrowsAsync<GoogleApiException>(() => drive.CreateSpreadsheetAsync("folder-1", "x", [1]));
    }
}
