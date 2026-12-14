using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.SharedKernel.Security;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>Members-only documents: permission matrix, upload validation, download headers and path safety.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class MemberDocumentsTests(ApiFixture fixture)
{
    private AdminMembersHost Host => AdminMembersHost.Shared(fixture);

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF\n");

    private static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<string> Code(HttpResponseMessage response) =>
        (await ApiClient.JsonAsync(response)).GetProperty("code").GetString()!;

    private static MultipartFormDataContent Form(byte[]? file, string fileName = "acta.pdf", string? title = "Acta de la asamblea", string? category = "actas", string? date = null)
    {
        var form = new MultipartFormDataContent();
        if (title is not null)
        {
            form.Add(new StringContent(title), "title");
        }

        if (category is not null)
        {
            form.Add(new StringContent(category), "category");
        }

        form.Add(new StringContent(date ?? Today), "date");
        if (file is not null)
        {
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "file", fileName);
        }

        return form;
    }

    private static Task<HttpResponseMessage> UploadAsync(ApiClient admin, MultipartFormDataContent form) =>
        admin.SendAsync(HttpMethod.Post, "/api/admin/member-documents", content: form);

    private async Task<(ApiClient Client, Guid AccountId)> MemberAsync()
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        await Host.AddPeriodAsync(accountId, DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(300));
        return (client, accountId);
    }

    private static async Task<Guid> UploadOkAsync(ApiClient admin, byte[]? file = null, string title = "Cuentas 2026", string category = "cuentas", string fileName = "cuentas.pdf")
    {
        var response = await UploadAsync(admin, Form(file ?? Pdf, fileName, title, category));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiClient.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    // ---- permission matrix ----

    [Fact]
    public async Task Members_endpoints_answer_401_to_anonymous_403_to_non_members_and_200_to_members()
    {
        var admin = await Host.AdminAsync();
        var id = await UploadOkAsync(admin);

        using (var anonymous = Host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/members/documents")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/members/documents/{id}/file")).StatusCode);
        }

        var (registered, _, _) = await Host.SignedInUserAsync();
        var list = await registered.GetAsync("/api/members/documents");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal("members_only", await Code(list));
        var file = await registered.GetAsync($"/api/members/documents/{id}/file");
        Assert.Equal(HttpStatusCode.Forbidden, file.StatusCode);
        Assert.Equal("members_only", await Code(file));

        var (member, _) = await MemberAsync();
        var ok = await member.GetAsync("/api/members/documents");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("no-store", ok.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var items = (await ApiClient.JsonAsync(ok)).GetProperty("items");
        Assert.Contains(items.EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);
        var item = items.EnumerateArray().First(i => i.GetProperty("id").GetGuid() == id);
        Assert.False(item.TryGetProperty("fileName", out _)); // members get no storage details
        Assert.False(item.TryGetProperty("storedName", out _));
    }

    [Fact]
    public async Task Admin_endpoints_need_the_board_role()
    {
        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/member-documents")).StatusCode);

        var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/admin/member-documents")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(editor, Form(Pdf))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.DeleteAsync($"/api/admin/member-documents/{Guid.NewGuid()}")).StatusCode);

        var (member, _) = await MemberAsync();
        Assert.True((await member.GetAsync("/api/admin/member-documents")).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        var board = await Host.AdminAsync();
        var listed = await board.GetAsync("/api/admin/member-documents");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Equal(20 * 1024 * 1024, (await ApiClient.JsonAsync(listed)).GetProperty("maxBytes").GetInt64());
    }

    [Fact]
    public async Task Writes_without_the_csrf_token_are_refused()
    {
        var admin = await Host.AdminAsync();
        var response = await admin.SendAsync(HttpMethod.Post, "/api/admin/member-documents", csrf: false, content: Form(Pdf));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("csrf_invalid", await Code(response));
    }

    // ---- upload, download ----

    [Fact]
    public async Task A_board_upload_can_be_downloaded_by_a_member_with_safe_headers_and_the_same_bytes()
    {
        var admin = await Host.AdminAsync(email: "secretaria@example.test");
        var upload = await UploadAsync(admin, Form(Pdf, "..\\..\\Acta 2026?.pdf", "Acta asamblea 2026", "actas", "2026-05-20"));
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        var created = await ApiClient.JsonAsync(upload);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal("actas", created.GetProperty("category").GetString());
        Assert.Equal("2026-05-20", created.GetProperty("date").GetString());
        Assert.Equal("application/pdf", created.GetProperty("contentType").GetString());
        Assert.Equal(Pdf.Length, created.GetProperty("size").GetInt64());
        Assert.Equal("secretaria@example.test", created.GetProperty("uploadedBy").GetString());
        Assert.Equal("Acta 2026.pdf", created.GetProperty("fileName").GetString());

        var (member, _) = await MemberAsync();
        var download = await member.GetAsync($"/api/members/documents/{id}/file");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("Acta 2026.pdf", download.Content.Headers.ContentDisposition.FileName?.Trim('"'));
        Assert.Contains("no-store", download.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Contains("private", download.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/documents/{Guid.NewGuid()}/file")).StatusCode);
        Assert.Equal("not_found", await Code(await member.GetAsync($"/api/members/documents/{Guid.NewGuid()}/file")));
    }

    [Fact]
    public async Task The_list_is_newest_first_by_document_date()
    {
        var admin = await Host.AdminAsync();
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(admin, Form(Pdf, title: "Acta antigua", date: "2001-01-01"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(admin, Form(Pdf, title: "Acta futura", date: DateTime.UtcNow.AddMonths(6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))).StatusCode);

        var (member, _) = await MemberAsync();
        var dates = (await ApiClient.JsonAsync(await member.GetAsync("/api/members/documents"))).GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("date").GetString()!).ToList();
        Assert.Equal(dates.OrderByDescending(d => d, StringComparer.Ordinal).ToList(), dates);
    }

    [Fact]
    public async Task Every_allowed_type_is_accepted_by_its_magic_bytes_whatever_the_file_name()
    {
        var admin = await Host.AdminAsync();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46 };
        var docx = Zip(("[Content_Types].xml", "<Types/>"), ("word/document.xml", "<w/>"));
        var xlsx = Zip(("[Content_Types].xml", "<Types/>"), ("xl/workbook.xml", "<w/>"));
        var odt = Zip(("mimetype", "application/vnd.oasis.opendocument.text"));
        var ods = Zip(("mimetype", "application/vnd.oasis.opendocument.spreadsheet"));
        var cases = new (byte[] Bytes, string Mime)[]
        {
            (png, "image/png"),
            (jpg, "image/jpeg"),
            (docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
            (xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
            (odt, "application/vnd.oasis.opendocument.text"),
            (ods, "application/vnd.oasis.opendocument.spreadsheet"),
        };
        foreach (var (bytes, mime) in cases)
        {
            var response = await UploadAsync(admin, Form(bytes, "whatever.bin"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(mime, (await ApiClient.JsonAsync(response)).GetProperty("contentType").GetString());
        }
    }

    [Fact]
    public async Task Files_of_other_types_are_rejected_even_with_an_allowed_name()
    {
        var admin = await Host.AdminAsync();
        var rejected = new Dictionary<string, byte[]>
        {
            ["exe"] = [.. "MZ"u8, .. new byte[100]],
            ["text"] = "hola, esto es texto"u8.ToArray(),
            ["html"] = "<html><script>alert(1)</script></html>"u8.ToArray(),
            ["plainzip"] = Zip(("a.txt", "x")),
            ["badzip"] = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3],
            ["odfother"] = Zip(("mimetype", "application/vnd.oasis.opendocument.presentation")),
        };
        foreach (var (name, bytes) in rejected)
        {
            var response = await UploadAsync(admin, Form(bytes, name + ".pdf"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("file_type_not_allowed", await Code(response));
        }
    }

    [Fact]
    public async Task A_file_over_20_MB_is_rejected_and_leaves_nothing_behind()
    {
        var admin = await Host.AdminAsync();
        var big = new byte[(20 * 1024 * 1024) + 1];
        Pdf.CopyTo(big, 0);
        var before = Directory.Exists(Host.DocumentsPath) ? Directory.GetFiles(Host.DocumentsPath).Length : 0;

        var response = await UploadAsync(admin, Form(big));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("file_too_large", await Code(response));
        Assert.Equal(before, Directory.GetFiles(Host.DocumentsPath).Length);
    }

    [Fact]
    public async Task Missing_or_invalid_fields_are_rejected_without_storing_the_file()
    {
        var admin = await Host.AdminAsync();
        var before = Directory.Exists(Host.DocumentsPath) ? Directory.GetFiles(Host.DocumentsPath).Length : 0;

        async Task<(HttpStatusCode, string)> Try(MultipartFormDataContent form)
        {
            var response = await UploadAsync(admin, form);
            return (response.StatusCode, await Code(response));
        }

        Assert.Equal((HttpStatusCode.BadRequest, "file_required"), await Try(Form(null)));
        Assert.Equal((HttpStatusCode.BadRequest, "title_invalid"), await Try(Form(Pdf, title: "ab")));
        Assert.Equal((HttpStatusCode.BadRequest, "title_invalid"), await Try(Form(Pdf, title: null)));
        Assert.Equal((HttpStatusCode.BadRequest, "category_invalid"), await Try(Form(Pdf, category: "secretos")));
        Assert.Equal((HttpStatusCode.BadRequest, "date_invalid"), await Try(Form(Pdf, date: "20-05-2026")));
        Assert.Equal((HttpStatusCode.BadRequest, "date_invalid"), await Try(Form(Pdf, date: "1950-01-01")));
        Assert.Equal(before, Directory.GetFiles(Host.DocumentsPath).Length);

        using var notMultipart = new StringContent("{}", Encoding.UTF8, "application/json");
        var json = await admin.SendAsync(HttpMethod.Post, "/api/admin/member-documents", content: notMultipart);
        Assert.Equal(HttpStatusCode.BadRequest, json.StatusCode);
    }

    // ---- edit, delete, audit ----

    [Fact]
    public async Task The_board_can_edit_and_delete_and_both_are_audited_without_the_title()
    {
        var admin = await Host.AdminAsync();
        var id = await UploadOkAsync(admin, title: "Titulo confidencial XYZ");
        var stored = Directory.GetFiles(Host.DocumentsPath, $"{id:N}.*").Single();

        var put = await admin.PutAsync($"/api/admin/member-documents/{id}", new { title = "Otro titulo", category = "otros", date = "2025-12-31" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var updated = await ApiClient.JsonAsync(put);
        Assert.Equal("Otro titulo", updated.GetProperty("title").GetString());
        Assert.Equal("otros", updated.GetProperty("category").GetString());
        Assert.Equal("2025-12-31", updated.GetProperty("date").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"/api/admin/member-documents/{id}", new { title = "x", category = "otros", date = "2025-12-31" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsync($"/api/admin/member-documents/{Guid.NewGuid()}", new { title = "Otro titulo", category = "otros", date = "2025-12-31" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/member-documents/{id}")).StatusCode);
        Assert.False(File.Exists(stored));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/admin/member-documents/{id}")).StatusCode);

        var (member, _) = await MemberAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/documents/{id}/file")).StatusCode);

        var audit = await Host.AuditAsync(id.ToString());
        Assert.Equal(["member_document.uploaded", "member_document.updated", "member_document.deleted"], audit.Select(a => a.Action));
        Assert.All(audit, a => Assert.DoesNotContain("confidencial", a.Data, StringComparison.OrdinalIgnoreCase));
        Assert.All(audit, a => Assert.Equal("junta@example.test", a.Actor));
    }

    // ---- Google Drive links (D-068) ----

    private const string DriveFolder = "https://drive.google.com/drive/folders/test-folder-id?usp=sharing";

    [Fact]
    public async Task Drive_links_are_managed_by_the_board_shown_only_to_members_and_audited_without_the_url()
    {
        var admin = await Host.AdminAsync();
        var created = await admin.PostAsync("/api/admin/member-links", new { title = "  Actas de asambleas generales ", category = "ACTAS", url = DriveFolder });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var link = await ApiClient.JsonAsync(created);
        var id = link.GetProperty("id").GetGuid();
        Assert.Equal("Actas de asambleas generales", link.GetProperty("title").GetString());
        Assert.Equal("actas", link.GetProperty("category").GetString());
        Assert.Equal(DriveFolder, link.GetProperty("url").GetString());
        Assert.Equal("junta@example.test", link.GetProperty("createdBy").GetString());

        var listed = await admin.GetAsync("/api/admin/member-links");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Contains((await ApiClient.JsonAsync(listed)).GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);

        using (var anonymous = Host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/member-links")).StatusCode);
        }

        var (registered, _, _) = await Host.SignedInUserAsync();
        var denied = await registered.GetAsync("/api/members/documents");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain("test-folder-id", await denied.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var (member, _) = await MemberAsync();
        var ok = await member.GetAsync("/api/members/documents");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var memberLink = (await ApiClient.JsonAsync(ok)).GetProperty("links").EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == id);
        Assert.Equal(DriveFolder, memberLink.GetProperty("url").GetString());
        Assert.False(memberLink.TryGetProperty("createdBy", out _));

        var put = await admin.PutAsync($"/api/admin/member-links/{id}", new { title = "Cuentas anuales", category = "cuentas", url = "https://docs.google.com/spreadsheets/d/abc/edit" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("cuentas", (await ApiClient.JsonAsync(put)).GetProperty("category").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsync($"/api/admin/member-links/{Guid.NewGuid()}", new { title = "Cuentas anuales", category = "cuentas", url = DriveFolder })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/member-links/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/admin/member-links/{id}")).StatusCode);
        var after = await ApiClient.JsonAsync(await member.GetAsync("/api/members/documents"));
        Assert.DoesNotContain(after.GetProperty("links").EnumerateArray(), l => l.GetProperty("id").GetGuid() == id);

        var audit = await Host.AuditAsync(id.ToString());
        Assert.Equal(["member_link.created", "member_link.updated", "member_link.deleted"], audit.Select(a => a.Action));
        Assert.All(audit, a => Assert.DoesNotContain("google", a.Data, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("http://drive.google.com/drive/folders/x")]
    [InlineData("https://evil.example/drive/folders/x")]
    [InlineData("https://drive.google.com.evil.example/x")]
    [InlineData("https://user:pass@drive.google.com/x")]
    [InlineData("https://drive.google.com:8443/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/area-socios")]
    [InlineData("")]
    public async Task Drive_links_accept_only_https_google_drive_or_docs_addresses(string url)
    {
        var admin = await Host.AdminAsync();
        var response = await admin.PostAsync("/api/admin/member-links", new { title = "Actas", category = "actas", url });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("url_invalid", await Code(response));
    }

    [Fact]
    public async Task Drive_links_validate_title_category_role_and_csrf()
    {
        var admin = await Host.AdminAsync();
        Assert.Equal("title_invalid", await Code(await admin.PostAsync("/api/admin/member-links", new { title = "x", category = "actas", url = DriveFolder })));
        Assert.Equal("category_invalid", await Code(await admin.PostAsync("/api/admin/member-links", new { title = "Actas", category = "fotos", url = DriveFolder })));

        var noCsrf = await admin.PostAsync("/api/admin/member-links", new { title = "Actas", category = "actas", url = DriveFolder }, csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);

        var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/admin/member-links")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync("/api/admin/member-links", new { title = "Actas", category = "actas", url = DriveFolder })).StatusCode);
    }

    // ---- path safety ----

    [Fact]
    public async Task Ids_that_are_not_guids_never_reach_the_file_system()
    {
        var (member, _) = await MemberAsync();
        foreach (var attempt in new[] { "..%2F..%2Fappsettings.json", "..%5C..%5Cappsettings.json", "%2E%2E%2Fmanifest.json", "manifest.json" })
        {
            var response = await member.GetAsync($"/api/members/documents/{attempt}/file");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task A_tampered_manifest_cannot_make_the_API_serve_a_file_outside_the_documents_folder()
    {
        var admin = await Host.AdminAsync();
        await UploadOkAsync(admin); // makes sure the folder and manifest exist
        var manifestPath = Path.Combine(Host.DocumentsPath, "manifest.json");
        var original = await File.ReadAllTextAsync(manifestPath);
        var outside = Path.Combine(Path.GetDirectoryName(Host.DocumentsPath)!, $"outside-{Guid.NewGuid():N}.pdf");
        await File.WriteAllBytesAsync(outside, Pdf);
        var evilId = Guid.NewGuid();
        try
        {
            var nodes = new Dictionary<string, string>
            {
                ["traversal"] = "../" + Path.GetFileName(outside),
                ["absolute"] = outside,
                ["backslash"] = "..\\" + Path.GetFileName(outside),
            };
            var (member, _) = await MemberAsync();
            foreach (var (_, stored) in nodes)
            {
                var array = JsonNode.Parse(original)!.AsArray();
                array.Add(new JsonObject
                {
                    ["id"] = evilId,
                    ["title"] = "Malicioso",
                    ["category"] = "otros",
                    ["date"] = "2026-01-01",
                    ["fileName"] = "x.pdf",
                    ["storedName"] = stored,
                    ["size"] = Pdf.Length,
                    ["contentType"] = "application/pdf",
                    ["uploadedAt"] = DateTimeOffset.UtcNow,
                });
                await File.WriteAllTextAsync(manifestPath, array.ToJsonString());
                var response = await member.GetAsync($"/api/members/documents/{evilId}/file");
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }
        finally
        {
            await File.WriteAllTextAsync(manifestPath, original);
            File.Delete(outside);
        }
    }

    [Fact]
    public void Download_names_drop_paths_and_odd_characters_and_use_the_proven_extension()
    {
        Assert.Equal("Acta 2026.pdf", Ams.Membership.Documents.MemberDocumentEndpoints.SafeFileName("..\\..\\Acta 2026?.exe", "t", "pdf"));
        Assert.Equal("documento.pdf", Ams.Membership.Documents.MemberDocumentEndpoints.SafeFileName("../..", "...", "pdf"));
        Assert.Equal("Cuentas 2026.xlsx", Ams.Membership.Documents.MemberDocumentEndpoints.SafeFileName(null, "Cuentas 2026", "xlsx"));
        Assert.True(Ams.Membership.Documents.MemberDocumentEndpoints.SafeFileName(new string('a', 500), "t", "pdf").Length <= 104);
    }
}
