#pragma warning disable CA1861 // inline arrays in request bodies are fine
using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Google;
using Ams.Google.Testing;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>"Guardar en Drive" for the member export and the VAT report, against an in-memory Drive.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class DriveExportTests(ApiFixture fixture)
{
    private const string Folder = "folder-for-tests";

    private sealed class Host : IDisposable
    {
        public required WebApplicationFactory<Program> Factory { get; init; }

        public required FakeGoogleDrive Drive { get; init; }

        public async Task<ApiClient> BoardAsync()
        {
            var client = new ApiClient(Factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = false,
                AllowAutoRedirect = false,
            }));
            await AdminTestAuth.SignInAsync(client);
            return client;
        }

        public void Dispose() => Factory.Dispose();
    }

    private Host Start(bool configured = true)
    {
        var drive = new FakeGoogleDrive();
        var factory = fixture.Factory.WithWebHostBuilder(b =>
        {
            if (configured)
            {
                b.UseSetting("Google:ExportFolderId", Folder);
                b.UseSetting("Google:ServiceAccountKeyPath", "/keys/not-used-by-the-fake.json");
            }

            b.ConfigureServices(s =>
            {
                s.RemoveOutboxDispatcher();
                s.RemoveAll<IGoogleDrive>();
                s.AddSingleton<IGoogleDrive>(drive);
            });
        });
        return new Host { Factory = factory, Drive = drive };
    }

    [Fact]
    public async Task The_member_export_becomes_a_sheet_in_the_board_folder()
    {
        using var host = Start();
        using var board = await host.BoardAsync();

        var me = await ApiClient.JsonAsync(await board.GetAsync("/api/admin/me"));
        Assert.True(me.GetProperty("driveExport").GetBoolean());

        var response = await board.PostAsync("/api/admin/members/export/drive", new { format = "csv", columns = new[] { "firstName", "lastName" } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ApiClient.JsonAsync(response);
        Assert.StartsWith("https://docs.google.com/spreadsheets/d/", body.GetProperty("url").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("Socios ", body.GetProperty("name").GetString(), StringComparison.Ordinal);

        var (folder, name, xlsx) = Assert.Single(host.Drive.Created);
        Assert.Equal(Folder, folder);
        Assert.Equal(body.GetProperty("name").GetString(), name);
        using var workbook = new XLWorkbook(new MemoryStream(xlsx)); // always xlsx, whatever format was asked
        Assert.Equal("Nombre", workbook.Worksheet("Socios").Cell(1, 1).GetString());

        // Sensitive columns keep their rules.
        var sensitive = await board.PostAsync("/api/admin/members/export/drive", new { columns = new[] { "nif" }, includeSensitive = true });
        Assert.Equal(HttpStatusCode.BadRequest, sensitive.StatusCode);
    }

    [Fact]
    public async Task The_vat_report_becomes_a_sheet_and_a_drive_failure_is_a_502()
    {
        using var host = Start();
        using var board = await host.BoardAsync();

        var response = await board.PostAsync("/api/admin/reports/vat/export/drive", new { year = 2027, quarter = 2 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("Informe IVA 2027 2T (", (await ApiClient.JsonAsync(response)).GetProperty("name").GetString(), StringComparison.Ordinal);

        host.Drive.Fail = true;
        var failed = await board.PostAsync("/api/admin/reports/vat/export/drive", new { year = 2027 });
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Contains("drive_failed", await failed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_folder_the_option_is_off()
    {
        using var host = Start(configured: false);
        using var board = await host.BoardAsync();

        Assert.False((await ApiClient.JsonAsync(await board.GetAsync("/api/admin/me"))).GetProperty("driveExport").GetBoolean());
        var response = await board.PostAsync("/api/admin/members/export/drive", new { });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("drive_not_configured", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(host.Drive.Created);
    }
}
