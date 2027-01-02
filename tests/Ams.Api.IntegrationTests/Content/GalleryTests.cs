using System.Net;
using System.Text;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Api.IntegrationTests.Membership;
using Ams.Content.Galleries;
using Ams.Content.Infrastructure;
using Ams.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace Ams.Api.IntegrationTests.Content;

/// <summary>Galleries (phase 3, D-090): photo processing, the nightly Drive sync, the panel and the members' view.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class GalleryTests(ApiFixture fixture)
{
    private AdminMembersHost Host => AdminMembersHost.WithGalleries(fixture);

    // ---- photo processing ----

    [Fact]
    public void A_photo_becomes_two_webp_versions_without_metadata_and_never_enlarged()
    {
        var jpeg = WithExif(Jpeg(3200, 1600, SKColors.Red, SKColors.Blue), orientation: 1, gps: true);
        Assert.Contains("GPS-SECRET", Encoding.ASCII.GetString(jpeg), StringComparison.Ordinal);

        var photo = PhotoProcessor.Process(jpeg)!;
        Assert.Equal((1600, 800), (photo.Width, photo.Height));
        Assert.Equal((1600, 800), Size(photo.Large));
        Assert.Equal((400, 200), Size(photo.Small));
        foreach (var version in new[] { photo.Large, photo.Small })
        {
            Assert.Equal("RIFF", Encoding.ASCII.GetString(version, 0, 4));
            Assert.Equal("WEBP", Encoding.ASCII.GetString(version, 8, 4));
            var text = Encoding.ASCII.GetString(version);
            Assert.DoesNotContain("Exif", text, StringComparison.Ordinal);
            Assert.DoesNotContain("GPS-SECRET", text, StringComparison.Ordinal);
        }

        var small = PhotoProcessor.Process(Jpeg(300, 200, SKColors.Red, SKColors.Blue))!;
        Assert.Equal((300, 200), (small.Width, small.Height)); // not enlarged
        Assert.Equal((300, 200), Size(small.Small));
    }

    [Theory]
    [InlineData(1, 40, 20, "left")] // as stored
    [InlineData(3, 40, 20, "right")] // 180°
    [InlineData(6, 20, 40, "top")] // 90° clockwise: the left half ends on top
    [InlineData(8, 20, 40, "bottom")] // 90° counter-clockwise
    public void The_exif_orientation_is_applied(int orientation, int width, int height, string redSide)
    {
        var photo = PhotoProcessor.Process(WithExif(Jpeg(40, 20, SKColors.Red, SKColors.Blue), orientation))!;
        Assert.Equal((width, height), (photo.Width, photo.Height));
        using var bitmap = SKBitmap.Decode(photo.Large);
        var probe = redSide switch
        {
            "left" => bitmap.GetPixel(2, height / 2),
            "right" => bitmap.GetPixel(width - 3, height / 2),
            "top" => bitmap.GetPixel(width / 2, 2),
            _ => bitmap.GetPixel(width / 2, height - 3),
        };
        Assert.True(probe.Red > 200 && probe.Blue < 60, $"expected red on the {redSide}, got {probe}");
    }

    [Fact]
    public void Files_that_are_not_readable_images_are_refused()
    {
        Assert.Null(PhotoProcessor.Process(Encoding.ASCII.GetBytes("not an image at all")));
        Assert.Null(PhotoProcessor.Process([]));
    }

    [Theory]
    [InlineData("Open de Madrid", "open-de-madrid")]
    [InlineData("Campeonato de España 2026", "campeonato-de-espana-2026")]
    [InlineData("¡Quedada  en el Retiro!", "quedada-en-el-retiro")]
    [InlineData("???", "galeria")]
    public void Slugs_are_plain(string title, string slug) => Assert.Equal(slug, GalleryService.Slugify(title));

    [Fact]
    public void Photographers_get_unique_slugs()
    {
        var slugs = GalleryService.PhotographerSlugs(["Bryant", null, "José Luis", "jose luis", "Bryant"]);
        Assert.Equal(3, slugs.Count);
        Assert.Equal("bryant", slugs["Bryant"]);
        Assert.Equal(["jose-luis", "jose-luis-2"], new[] { slugs["José Luis"], slugs["jose luis"] }.Order());
    }

    [Theory]
    [InlineData("2027", 2027)]
    [InlineData(" 2026 ", 2026)]
    [InlineData("Open 2027", null)]
    [InlineData("1999", null)]
    [InlineData("-2027", null)]
    public void Only_year_folders_count(string name, int? year) => Assert.Equal(year, GalleryService.YearOf(name));

    // ---- sync, panel and members ----

    [Fact]
    public async Task A_drive_folder_becomes_a_members_gallery_once_published()
    {
        // Galerías/2027/<gallery>/ with two photos and a HEIC, and a photographer folder Bryant/ with one more.
        var folder = "folder-" + Guid.NewGuid().ToString("N")[..8];
        var name = "Open de Madrid " + folder;
        Host.Drive.AddFolder(AdminMembersHost.GalleriesFolderId, folder + "-year", "2027");
        Host.Drive.AddFolder(AdminMembersHost.GalleriesFolderId, folder + "-loose", "Sin año " + folder);
        Host.Drive.AddFolder(folder + "-year", folder, name);
        Host.Drive.AddFolder(folder, folder + "-bryant", "Bryant");
        Host.Drive.AddFolder(folder, folder + "-ana", "Ana López");
        Host.Drive.PutImage(folder + "-bryant", folder + "-e", "e.jpg", Jpeg(640, 480, SKColors.Red, SKColors.Blue));
        Host.Drive.PutImage(folder, folder + "-a", "a.jpg", Jpeg(800, 600, SKColors.Red, SKColors.Blue));
        Host.Drive.PutImage(folder, folder + "-b", "b.jpg", Jpeg(600, 800, SKColors.Green, SKColors.Blue));
        Host.Drive.PutImage(folder, folder + "-c", "c.heic", Encoding.ASCII.GetBytes("not decodable"), "image/heic");

        // A content editor manages galleries; a member without a role cannot.
        var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor, "editor@example.test");
        var view = await ApiClient.JsonAsync(await editor.GetAsync("/api/admin/galleries"));
        Assert.True(view.GetProperty("driveConfigured").GetBoolean());
        var folders = await ApiClient.JsonAsync(await editor.GetAsync("/api/admin/galleries/folders"));
        Assert.Contains(folders.EnumerateArray(), f => f.GetProperty("id").GetString() == folder && f.GetProperty("name").GetString() == name && f.GetProperty("year").GetInt32() == 2027);
        Assert.DoesNotContain(folders.EnumerateArray(), f => f.GetProperty("id").GetString() is { } id && id.StartsWith(folder + "-", StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PostAsync("/api/admin/galleries", new { title = "Open", date = "2027-03-01", driveFolderId = "not-a-gallery-folder" })).StatusCode);
        var wrongYear = await editor.PostAsync("/api/admin/galleries", new { title = name, date = "2026-12-31", driveFolderId = folder });
        Assert.Equal("date_not_in_year", (await ApiClient.JsonAsync(wrongYear)).GetProperty("code").GetString());
        var created = await editor.PostAsync("/api/admin/galleries", new { title = name, date = "2027-03-01", description = "Fotos del open", driveFolderId = folder });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var galleryId = (await ApiClient.JsonAsync(created)).GetProperty("id").GetGuid();
        var slug = "2027/" + (await ApiClient.JsonAsync(created)).GetProperty("slug").GetString()!;
        Assert.Equal(2027, (await ApiClient.JsonAsync(created)).GetProperty("year").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await editor.PostAsync("/api/admin/galleries", new { title = "Otra", date = "2027-03-01", driveFolderId = folder })).StatusCode);
        Assert.DoesNotContain((await ApiClient.JsonAsync(await editor.GetAsync("/api/admin/galleries/folders"))).EnumerateArray(), f => f.GetProperty("id").GetString() == folder);

        // The night: two photos in, the HEIC reported.
        await SyncAsync();
        var detail = await ApiClient.JsonAsync(await editor.GetAsync($"/api/admin/galleries/{galleryId}"));
        Assert.Equal("2027 / " + name, detail.GetProperty("driveFolderName").GetString());
        var photos = detail.GetProperty("photos").EnumerateArray().ToList();
        Assert.Equal(["a.jpg", "b.jpg", "e.jpg"], photos.Select(p => p.GetProperty("fileName").GetString()));
        Assert.Equal([null, null, "Bryant"], photos.Select(p => p.GetProperty("photographer").GetString()));
        var e = photos[2].GetProperty("id").GetGuid();
        Assert.Equal((800, 600), (photos[0].GetProperty("width").GetInt32(), photos[0].GetProperty("height").GetInt32()));
        Assert.Contains("c.heic", detail.GetProperty("lastSyncError").GetString(), StringComparison.Ordinal);
        var a = photos[0].GetProperty("id").GetGuid();
        var b = photos[1].GetProperty("id").GetGuid();
        var adminPhoto = await editor.GetAsync($"/api/admin/galleries/{galleryId}/photos/{a}/s");
        Assert.Equal("image/webp", adminPhoto.Content.Headers.ContentType!.MediaType);

        // Nothing for members until it is published.
        var (member, _) = await MemberAsync();
        Assert.DoesNotContain((await ApiClient.JsonAsync(await member.GetAsync("/api/members/galleries"))).EnumerateArray(), g => "2027/" + g.GetProperty("slug").GetString() == slug);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/galleries/{slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/galleries/{slug}/photos/{a}/s")).StatusCode);

        // Hide b, order b before a, cover a, publish.
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PutAsync($"/api/admin/galleries/{galleryId}/photos/{b}", new { hidden = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PutAsync($"/api/admin/galleries/{galleryId}/cover", new { photoId = b })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PutAsync($"/api/admin/galleries/{galleryId}/cover", new { photoId = a })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PutAsync($"/api/admin/galleries/{galleryId}/order", new { photoIds = new[] { a } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PutAsync($"/api/admin/galleries/{galleryId}/order", new { photoIds = new[] { e, b, a } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PutAsync($"/api/admin/galleries/{galleryId}", new { title = name, date = "2027-03-01", description = "Fotos del open", published = true })).StatusCode);

        var list = await ApiClient.JsonAsync(await member.GetAsync("/api/members/galleries"));
        var item = list.EnumerateArray().Single(g => "2027/" + g.GetProperty("slug").GetString() == slug);
        Assert.Equal(2027, item.GetProperty("year").GetInt32());
        Assert.Equal(2, item.GetProperty("photos").GetInt32());
        Assert.Equal(1, item.GetProperty("photographers").GetInt32());
        Assert.Equal(a, item.GetProperty("cover").GetProperty("id").GetGuid());
        var gallery = await ApiClient.JsonAsync(await member.GetAsync($"/api/members/galleries/{slug}"));
        // Photos without a photographer first (even though e was put first in the panel), then each photographer's.
        Assert.Equal([a, e], gallery.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        Assert.Equal([null, "bryant"], gallery.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("photographer").GetString()));
        var photographer = Assert.Single(gallery.GetProperty("photographers").EnumerateArray());
        Assert.Equal(("bryant", "Bryant", 1), (photographer.GetProperty("slug").GetString(), photographer.GetProperty("name").GetString(), photographer.GetProperty("photos").GetInt32()));
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/galleries/2026/{slug[5..]}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/galleries/2026/{slug[5..]}/photos/{a}/s")).StatusCode);
        var file = await member.GetAsync($"/api/members/galleries/{slug}/photos/{a}/l");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("image/webp", file.Content.Headers.ContentType!.MediaType);
        Assert.Contains("private", file.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/galleries/{slug}/photos/{b}/s")).StatusCode); // hidden

        // Not a member, not signed in, not the panel.
        var (registered, _, _) = await Host.SignedInUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await registered.GetAsync($"/api/members/galleries/{slug}/photos/{a}/s")).StatusCode);
        using (var anonymous = Host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/members/galleries")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/admin/galleries/{galleryId}")).StatusCode);
        }

        // Next night: a changed in Drive (new version), b deleted in Drive, a new photo goes last.
        var oldVersion = photos[0].GetProperty("version").GetString();
        Host.Drive.PutImage(folder, folder + "-a", "a.jpg", Jpeg(1000, 500, SKColors.Red, SKColors.Blue));
        Host.Drive.DeleteFile(folder + "-b");
        Host.Drive.DeleteFile(folder + "-c");
        Host.Drive.PutImage(folder, folder + "-d", "d.jpg", Jpeg(500, 500, SKColors.Red, SKColors.Blue));
        // e moved from Bryant/ to Ana López/ (same file): only its photographer changes.
        Host.Drive.PutImage(folder + "-ana", folder + "-e", "e.jpg", Jpeg(640, 480, SKColors.Red, SKColors.Blue));
        await SyncAsync();
        detail = await ApiClient.JsonAsync(await editor.GetAsync($"/api/admin/galleries/{galleryId}"));
        photos = detail.GetProperty("photos").EnumerateArray().ToList();
        Assert.Equal(["e.jpg", "a.jpg", "d.jpg"], photos.Select(p => p.GetProperty("fileName").GetString()));
        Assert.Equal(e, photos[0].GetProperty("id").GetGuid());
        Assert.Equal("Ana López", photos[0].GetProperty("photographer").GetString());
        Assert.Equal(a, photos[1].GetProperty("id").GetGuid()); // same photo, same cover
        Assert.NotEqual(oldVersion, photos[1].GetProperty("version").GetString());
        Assert.Equal((1000, 500), (photos[1].GetProperty("width").GetInt32(), photos[1].GetProperty("height").GetInt32()));
        gallery = await ApiClient.JsonAsync(await member.GetAsync($"/api/members/galleries/{slug}"));
        Assert.Equal(["ana-lopez"], gallery.GetProperty("photographers").EnumerateArray().Select(p => p.GetProperty("slug").GetString()));
        Assert.Equal(JsonValueKindNull, detail.GetProperty("lastSyncError").ValueKind);
        Assert.False(File.Exists(Path.Combine(Host.GalleriesPath, galleryId.ToString("N"), $"{b:N}-s.webp")));

        // A folder that disappears is reported, the photos stay.
        Host.Drive.Fail = true;
        try
        {
            await SyncAsync();
        }
        finally
        {
            Host.Drive.Fail = false;
        }

        detail = await ApiClient.JsonAsync(await editor.GetAsync($"/api/admin/galleries/{galleryId}"));
        Assert.Contains("Drive", detail.GetProperty("lastSyncError").GetString(), StringComparison.Ordinal);
        Assert.Equal(3, detail.GetProperty("photos").GetArrayLength());

        // Deleting the gallery removes the web versions only.
        Assert.Equal(HttpStatusCode.NoContent, (await editor.DeleteAsync($"/api/admin/galleries/{galleryId}")).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(Host.GalleriesPath, galleryId.ToString("N"))));
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/members/galleries/{slug}")).StatusCode);
        Assert.Equal(3, await Audits(galleryId.ToString()));
    }

    private const System.Text.Json.JsonValueKind JsonValueKindNull = System.Text.Json.JsonValueKind.Null;

    private async Task SyncAsync()
    {
        await using var scope = Host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GallerySyncService>().SyncAllAsync(default);
    }

    private async Task<int> Audits(string galleryId)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Ams.Audit.Infrastructure.AuditDbContext>();
        return await db.AuditLog.CountAsync(e => e.EntityId == galleryId && e.Action.StartsWith("content.gallery_") && e.Action != "content.gallery_cover_set" && e.Action != "content.gallery_reordered");
    }

    private async Task<(ApiClient Client, Guid AccountId)> MemberAsync()
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        await Host.AddPeriodAsync(accountId, DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(300));
        return (client, accountId);
    }

    // ---- images ----

    private static (int Width, int Height) Size(byte[] image)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(image));
        return (codec.Info.Width, codec.Info.Height);
    }

    /// <summary>A JPEG whose left half is <paramref name="left"/> and right half <paramref name="right"/>.</summary>
    private static byte[] Jpeg(int width, int height, SKColor left, SKColor right)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            using var l = new SKPaint { Color = left };
            using var r = new SKPaint { Color = right };
            canvas.DrawRect(0, 0, width / 2f, height, l);
            canvas.DrawRect(width / 2f, 0, width - (width / 2f), height, r);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        return data.ToArray();
    }

    /// <summary>Inserts an EXIF block (orientation, and optionally a GPS text) right after the JPEG's SOI marker.</summary>
    private static byte[] WithExif(byte[] jpeg, int orientation, bool gps = false)
    {
        var tiff = new List<byte> { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8 };
        var entries = gps ? 2 : 1;
        tiff.AddRange([0, (byte)entries]);
        tiff.AddRange([0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0]); // Orientation, SHORT
        var secret = Encoding.ASCII.GetBytes("GPS-SECRET\0");
        if (gps)
        {
            var offset = 8 + 2 + (entries * 12) + 4;
            tiff.AddRange([0x01, 0x0E, 0, 2, 0, 0, 0, (byte)secret.Length, 0, 0, 0, (byte)offset]); // ImageDescription, ASCII
        }

        tiff.AddRange([0, 0, 0, 0]);
        if (gps)
        {
            tiff.AddRange(secret);
        }

        var payload = Encoding.ASCII.GetBytes("Exif\0\0").Concat(tiff).ToArray();
        var length = payload.Length + 2;
        var app1 = new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)(length & 0xFF) }.Concat(payload);
        return jpeg.Take(2).Concat(app1).Concat(jpeg.Skip(2)).ToArray();
    }
}
