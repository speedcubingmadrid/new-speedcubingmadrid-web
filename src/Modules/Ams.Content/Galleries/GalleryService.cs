using System.Globalization;
using System.Text;
using Ams.Content.Infrastructure;
using Ams.Google;
using Ams.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ams.Content.Galleries;

// ---- panel ----

internal sealed record GalleryListItem(
    Guid Id,
    string Slug,
    string Title,
    DateOnly Date,
    bool Published,
    int Photos,
    int HiddenPhotos,
    Guid? CoverPhotoId,
    DateTimeOffset? LastSyncedAt,
    string? LastSyncError);

internal sealed record GalleriesView(bool DriveConfigured, IReadOnlyList<GalleryListItem> Items);

internal sealed record DriveFolderItem(string Id, string Name);

internal sealed record AdminPhotoItem(Guid Id, string FileName, int Width, int Height, int Position, bool Hidden, string Version);

internal sealed record GalleryDetail(
    Guid Id,
    string Slug,
    string Title,
    DateOnly Date,
    string? Description,
    string DriveFolderId,
    string? DriveFolderName,
    bool Published,
    Guid? CoverPhotoId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSyncedAt,
    string? LastSyncError,
    IReadOnlyList<AdminPhotoItem> Photos);

internal sealed record CreateGalleryBody(string? Title, DateOnly? Date, string? Description, string? DriveFolderId);

internal sealed record UpdateGalleryBody(string? Title, DateOnly? Date, string? Description, bool? Published);

internal sealed record GalleryCreated(Guid Id, string Slug);

internal sealed record CoverBody(Guid? PhotoId);

internal sealed record PhotoOrderBody(IReadOnlyList<Guid>? PhotoIds);

internal sealed record PhotoBody(bool? Hidden);

// ---- members ----

internal sealed record MemberGalleryItem(string Slug, string Title, DateOnly Date, string? Description, int Photos, MemberPhotoItem? Cover);

internal sealed record MemberPhotoItem(Guid Id, int Width, int Height, string Version);

internal sealed record MemberGalleryDetail(string Slug, string Title, DateOnly Date, string? Description, IReadOnlyList<MemberPhotoItem> Photos);

/// <summary>Galleries (phase 3, D-090): the panel's management and the members' view. Photos come only from the nightly sync.</summary>
internal sealed class GalleryService(ContentDbContext db, IGoogleDrive drive, IOptions<GoogleOptions> google, GalleryStore store, TimeProvider time)
{
    public const int TitleMin = 3;
    public const int TitleMax = 150;
    public const int DescriptionMax = 2000;
    private static readonly DateOnly MinDate = new(2000, 1, 1);

    public async Task<GalleriesView> ListAsync(CancellationToken ct)
    {
        var items = await db.Galleries.AsNoTracking()
            .OrderByDescending(g => g.Date).ThenBy(g => g.Title)
            .Select(g => new GalleryListItem(
                g.Id,
                g.Slug,
                g.Title,
                g.Date,
                g.Published,
                g.Photos.Count,
                g.Photos.Count(p => p.Hidden),
                g.CoverPhotoId,
                g.LastSyncedAt,
                g.LastSyncError))
            .ToListAsync(ct);
        return new GalleriesView(google.Value.GalleriesEnabled, items);
    }

    /// <summary>Subfolders of "Galerías" not linked to a gallery yet.</summary>
    public async Task<Result<IReadOnlyList<DriveFolderItem>>> FreeFoldersAsync(CancellationToken ct)
    {
        if (await FoldersAsync(ct) is not { } folders)
        {
            return DriveError();
        }

        var used = await db.Galleries.AsNoTracking().Select(g => g.DriveFolderId).ToListAsync(ct);
        return Result.Success<IReadOnlyList<DriveFolderItem>>(folders
            .Where(f => !used.Contains(f.Id))
            .Select(f => new DriveFolderItem(f.Id, f.Name))
            .ToList());
    }

    public async Task<Result<GalleryDetail>> GetAsync(Guid id, CancellationToken ct)
    {
        var gallery = await db.Galleries.AsNoTracking().Include(g => g.Photos).SingleOrDefaultAsync(g => g.Id == id, ct);
        if (gallery is null)
        {
            return NotFound();
        }

        string? folderName = null;
        if (await FoldersAsync(ct) is { } folders)
        {
            folderName = folders.FirstOrDefault(f => f.Id == gallery.DriveFolderId)?.Name;
        }

        return Result.Success(new GalleryDetail(
            gallery.Id,
            gallery.Slug,
            gallery.Title,
            gallery.Date,
            gallery.Description,
            gallery.DriveFolderId,
            folderName,
            gallery.Published,
            gallery.CoverPhotoId,
            gallery.CreatedAt,
            gallery.LastSyncedAt,
            gallery.LastSyncError,
            gallery.Photos
                .OrderBy(p => p.Position).ThenBy(p => p.FileName, StringComparer.Ordinal)
                .Select(p => new AdminPhotoItem(p.Id, p.FileName, p.Width, p.Height, p.Position, p.Hidden, Version(p)))
                .ToList()));
    }

    public async Task<Result<GalleryCreated>> CreateAsync(CreateGalleryBody body, CancellationToken ct)
    {
        if (Validate(body.Title, body.Date, body.Description) is { } invalid)
        {
            return Result.Failure<GalleryCreated>(invalid);
        }

        if (!google.Value.GalleriesEnabled)
        {
            return Result.Failure<GalleryCreated>(Error.Conflict("galleries_not_configured", "Drive folder for galleries not configured."));
        }

        if (await FoldersAsync(ct) is not { } folders)
        {
            return Result.Failure<GalleryCreated>(DriveError().Error);
        }

        var folderId = body.DriveFolderId?.Trim();
        if (folderId is null || folders.All(f => f.Id != folderId))
        {
            return Result.Failure<GalleryCreated>(Error.Validation("drive_folder_invalid", "Pick a subfolder of the galleries folder."));
        }

        if (await db.Galleries.AnyAsync(g => g.DriveFolderId == folderId, ct))
        {
            return Result.Failure<GalleryCreated>(Error.Conflict("drive_folder_in_use", "That folder already feeds another gallery."));
        }

        var now = time.GetUtcNow();
        var gallery = new Gallery
        {
            Id = Guid.CreateVersion7(),
            Slug = await UniqueSlugAsync(Slugify(body.Title!, body.Date!.Value), ct),
            Title = body.Title!.Trim(),
            Date = body.Date.Value,
            Description = Clean(body.Description),
            DriveFolderId = folderId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Galleries.Add(gallery);
        await db.SaveChangesAsync(ct);
        return Result.Success(new GalleryCreated(gallery.Id, gallery.Slug));
    }

    public async Task<Result<bool>> UpdateAsync(Guid id, UpdateGalleryBody body, CancellationToken ct)
    {
        if (Validate(body.Title, body.Date, body.Description) is { } invalid)
        {
            return Result.Failure<bool>(invalid);
        }

        var gallery = await db.Galleries.SingleOrDefaultAsync(g => g.Id == id, ct);
        if (gallery is null)
        {
            return Result.Failure<bool>(GalleryNotFound);
        }

        gallery.Title = body.Title!.Trim();
        gallery.Date = body.Date!.Value;
        gallery.Description = Clean(body.Description);
        gallery.Published = body.Published ?? gallery.Published;
        gallery.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Result.Success(gallery.Published);
    }

    /// <summary>Deletes the gallery and its web versions; the Drive folder and its photos stay.</summary>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var deleted = await db.Galleries.Where(g => g.Id == id).ExecuteDeleteAsync(ct) > 0;
        if (deleted)
        {
            store.DeleteGallery(id);
        }

        return deleted;
    }

    public async Task<Result<bool>> SetCoverAsync(Guid id, Guid? photoId, CancellationToken ct)
    {
        var gallery = await db.Galleries.SingleOrDefaultAsync(g => g.Id == id, ct);
        if (gallery is null)
        {
            return Result.Failure<bool>(GalleryNotFound);
        }

        if (photoId is { } p && !await db.GalleryPhotos.AnyAsync(x => x.Id == p && x.GalleryId == id && !x.Hidden, ct))
        {
            return Result.Failure<bool>(Error.Validation("photo_invalid", "Pick a visible photo of this gallery."));
        }

        gallery.CoverPhotoId = photoId;
        gallery.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Result.Success(true);
    }

    /// <summary>New order: every photo of the gallery, each once.</summary>
    public async Task<Result<bool>> ReorderAsync(Guid id, IReadOnlyList<Guid>? photoIds, CancellationToken ct)
    {
        var photos = await db.GalleryPhotos.Where(p => p.GalleryId == id).ToListAsync(ct);
        if (photos.Count == 0 && !await db.Galleries.AnyAsync(g => g.Id == id, ct))
        {
            return Result.Failure<bool>(GalleryNotFound);
        }

        if (photoIds is null || photoIds.Count != photos.Count || photoIds.Distinct().Count() != photos.Count || photoIds.Any(p => photos.All(x => x.Id != p)))
        {
            return Result.Failure<bool>(Error.Validation("order_invalid", "Send every photo of the gallery once."));
        }

        var position = photoIds.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
        foreach (var photo in photos)
        {
            photo.Position = position[photo.Id];
        }

        await db.SaveChangesAsync(ct);
        return Result.Success(true);
    }

    /// <summary>Hides or shows a photo; hiding the cover clears it.</summary>
    public async Task<Result<bool>> SetHiddenAsync(Guid id, Guid photoId, bool hidden, CancellationToken ct)
    {
        var photo = await db.GalleryPhotos.SingleOrDefaultAsync(p => p.Id == photoId && p.GalleryId == id, ct);
        if (photo is null)
        {
            return Result.Failure<bool>(Error.NotFound("photo_not_found", "No such photo."));
        }

        photo.Hidden = hidden;
        photo.UpdatedAt = time.GetUtcNow();
        if (hidden)
        {
            await db.Galleries.Where(g => g.Id == id && g.CoverPhotoId == photoId)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.CoverPhotoId, (Guid?)null), ct);
        }

        await db.SaveChangesAsync(ct);
        return Result.Success(hidden);
    }

    /// <summary>A photo file for the panel (hidden ones too).</summary>
    public async Task<FileStream?> OpenForAdminAsync(Guid id, Guid photoId, string size, CancellationToken ct) =>
        await db.GalleryPhotos.AnyAsync(p => p.Id == photoId && p.GalleryId == id, ct) ? store.OpenRead(id, photoId, size) : null;

    // ---- members ----

    public async Task<IReadOnlyList<MemberGalleryItem>> ListPublishedAsync(CancellationToken ct)
    {
        var galleries = await db.Galleries.AsNoTracking()
            .Where(g => g.Published)
            .OrderByDescending(g => g.Date).ThenBy(g => g.Title)
            .Select(g => new
            {
                g.Slug,
                g.Title,
                g.Date,
                g.Description,
                g.CoverPhotoId,
                Visible = g.Photos.Where(p => !p.Hidden).OrderBy(p => p.Position).Select(p => new { p.Id, p.Width, p.Height, p.Md5 }).ToList(),
            })
            .ToListAsync(ct);
        return galleries
            .Where(g => g.Visible.Count > 0)
            .Select(g =>
            {
                var cover = g.Visible.FirstOrDefault(p => p.Id == g.CoverPhotoId) ?? g.Visible[0];
                return new MemberGalleryItem(g.Slug, g.Title, g.Date, g.Description, g.Visible.Count, new MemberPhotoItem(cover.Id, cover.Width, cover.Height, Version(cover.Md5)));
            })
            .ToList();
    }

    public async Task<MemberGalleryDetail?> GetPublishedAsync(string slug, CancellationToken ct)
    {
        var gallery = await db.Galleries.AsNoTracking().Include(g => g.Photos).SingleOrDefaultAsync(g => g.Slug == slug && g.Published, ct);
        return gallery is null
            ? null
            : new MemberGalleryDetail(
                gallery.Slug,
                gallery.Title,
                gallery.Date,
                gallery.Description,
                gallery.Photos
                    .Where(p => !p.Hidden)
                    .OrderBy(p => p.Position).ThenBy(p => p.FileName, StringComparer.Ordinal)
                    .Select(p => new MemberPhotoItem(p.Id, p.Width, p.Height, Version(p)))
                    .ToList());
    }

    /// <summary>A visible photo of a published gallery.</summary>
    public async Task<FileStream?> OpenForMemberAsync(string slug, Guid photoId, string size, CancellationToken ct)
    {
        var galleryId = await db.GalleryPhotos.AsNoTracking()
            .Where(p => p.Id == photoId && !p.Hidden)
            .Join(db.Galleries.Where(g => g.Slug == slug && g.Published), p => p.GalleryId, g => g.Id, (p, g) => (Guid?)g.Id)
            .SingleOrDefaultAsync(ct);
        return galleryId is { } g2 ? store.OpenRead(g2, photoId, size) : null;
    }

    // ---- helpers ----

    internal static string Slugify(string title, DateOnly date)
    {
        var plain = new StringBuilder();
        foreach (var c in title.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            plain.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
        }

        var slug = string.Join('-', plain.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        var year = date.Year.ToString(CultureInfo.InvariantCulture);
        if (!slug.Contains(year, StringComparison.Ordinal))
        {
            slug = slug.Length == 0 ? year : $"{slug}-{year}";
        }

        return slug.Length > 100 ? slug[..100].TrimEnd('-') : slug;
    }

    private async Task<string> UniqueSlugAsync(string slug, CancellationToken ct)
    {
        var candidate = slug;
        for (var i = 2; await db.Galleries.AnyAsync(g => g.Slug == candidate, ct); i++)
        {
            candidate = $"{slug}-{i}";
        }

        return candidate;
    }

    private async Task<IReadOnlyList<DriveFolder>?> FoldersAsync(CancellationToken ct)
    {
        if (!google.Value.GalleriesEnabled)
        {
            return null;
        }

        try
        {
            return await drive.ListFoldersAsync(google.Value.GalleriesFolderId!, ct);
        }
        catch (GoogleApiException)
        {
            return null;
        }
    }

    private Result<IReadOnlyList<DriveFolderItem>> DriveError() =>
        Result.Failure<IReadOnlyList<DriveFolderItem>>(google.Value.GalleriesEnabled
            ? Error.Conflict("drive_unavailable", "Google Drive did not answer.")
            : Error.Conflict("galleries_not_configured", "Drive folder for galleries not configured."));

    private static Error? Validate(string? title, DateOnly? date, string? description)
    {
        var t = title?.Trim() ?? string.Empty;
        if (t.Length is < TitleMin or > TitleMax)
        {
            return Error.Validation("title_invalid", $"Title: {TitleMin}-{TitleMax} characters.");
        }

        if (date is not { } d || d < MinDate || d > DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1))
        {
            return Error.Validation("date_invalid", "Date out of range.");
        }

        return description?.Trim().Length > DescriptionMax ? Error.Validation("description_invalid", $"Description: at most {DescriptionMax} characters.") : null;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Version(GalleryPhoto p) => Version(p.Md5);

    /// <summary>Cache key of the photo URLs: changes when the file in Drive does.</summary>
    private static string Version(string md5) => md5.Length > 8 ? md5[..8] : md5;

    private static Error GalleryNotFound => Error.NotFound("gallery_not_found", "No such gallery.");

    private static Result<GalleryDetail> NotFound() => Result.Failure<GalleryDetail>(GalleryNotFound);
}
