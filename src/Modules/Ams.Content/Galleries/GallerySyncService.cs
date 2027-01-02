using Ams.Content.Contracts;
using Ams.Content.Infrastructure;
using Ams.Google;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Content.Galleries;

/// <summary>What one sync did (the Hangfire log and the tests read it).</summary>
internal sealed record GallerySyncSummary(int Galleries, int Added, int Updated, int Removed, int Problems);

/// <summary>
/// <c>sync-galleries</c> (spec "Galerías", D-090, D-092): every night at 03:00, for each gallery, lists the images of its Drive folder
/// and of its photographer subfolders, and
/// compares them with the stored photos by Drive id and MD5: new or changed files are downloaded and turned into their WebP
/// versions (<see cref="PhotoProcessor"/>), files gone from Drive (deleted or moved) are removed from the web. Photos keep their
/// order, hidden flag and cover. Files that cannot be read (HEIC, too large, damaged) are skipped and listed in the panel.
/// There is no way to run it from the web or the panel (spec); the Hangfire dashboard can trigger it for the board.
/// </summary>
internal sealed partial class GallerySyncService(
    ContentDbContext db,
    IGoogleDrive drive,
    IOptions<GoogleOptions> google,
    IOptions<GalleryOptions> options,
    GalleryStore store,
    TimeProvider time,
    ILogger<GallerySyncService> logger) : IContentJobs
{
    /// <summary>File names listed in the error text at most.</summary>
    private const int MaxNamesInError = 5;

    public async Task SyncGalleriesAsync(CancellationToken cancellationToken)
    {
        var summary = await SyncAllAsync(cancellationToken);
        LogSummary(summary.Galleries, summary.Added, summary.Updated, summary.Removed, summary.Problems);
    }

    public async Task<GallerySyncSummary> SyncAllAsync(CancellationToken ct)
    {
        if (!google.Value.GalleriesEnabled)
        {
            return new GallerySyncSummary(0, 0, 0, 0, 0);
        }

        var ids = await db.Galleries.AsNoTracking().OrderBy(g => g.Date).Select(g => g.Id).ToListAsync(ct);
        int added = 0, updated = 0, removed = 0, problems = 0;
        foreach (var id in ids)
        {
            var result = await SyncAsync(id, ct);
            added += result.Added;
            updated += result.Updated;
            removed += result.Removed;
            problems += result.Problems;
            db.ChangeTracker.Clear();
        }

        return new GallerySyncSummary(ids.Count, added, updated, removed, problems);
    }

    private async Task<GallerySyncSummary> SyncAsync(Guid galleryId, CancellationToken ct)
    {
        var gallery = await db.Galleries.Include(g => g.Photos).SingleAsync(g => g.Id == galleryId, ct);
        var now = time.GetUtcNow();
        List<(DriveImage File, string? Photographer)> files;
        try
        {
            files = await ListAsync(gallery.DriveFolderId, ct);
        }
        catch (GoogleApiException ex)
        {
            LogFolderFailed(ex, gallery.Slug);
            gallery.LastSyncError = "No se ha podido leer la carpeta de Drive (¿se ha borrado o movido?). Se intentará de nuevo esta noche.";
            await db.SaveChangesAsync(ct);
            return new GallerySyncSummary(1, 0, 0, 0, 1);
        }

        // Gone from Drive: gone from the web.
        var present = files.Select(f => f.File.Id).ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var photo in gallery.Photos.Where(p => !present.Contains(p.DriveFileId)).ToList())
        {
            store.DeletePhoto(gallery.Id, photo.Id);
            gallery.Photos.Remove(photo);
            db.GalleryPhotos.Remove(photo);
            if (gallery.CoverPhotoId == photo.Id)
            {
                gallery.CoverPhotoId = null;
            }

            removed++;
        }

        await db.SaveChangesAsync(ct);

        var byDriveId = gallery.Photos.ToDictionary(p => p.DriveFileId, StringComparer.Ordinal);
        var next = gallery.Photos.Count == 0 ? 0 : gallery.Photos.Max(p => p.Position) + 1;
        int added = 0, updated = 0;
        var failed = new List<string>();
        foreach (var (file, photographer) in files)
        {
            var md5 = file.Md5 ?? $"size:{file.Size}";
            byDriveId.TryGetValue(file.Id, out var existing);
            if (existing is not null && string.Equals(existing.Md5, md5, StringComparison.Ordinal))
            {
                // Moved to another photographer folder (or renamed folder): only the name changes.
                if (!string.Equals(existing.Photographer, photographer, StringComparison.Ordinal))
                {
                    existing.Photographer = photographer;
                    existing.UpdatedAt = now;
                    await db.SaveChangesAsync(ct);
                }

                continue;
            }

            var processed = await DownloadAsync(file, ct);
            if (processed is null)
            {
                failed.Add(file.Name);
                continue;
            }

            var photo = existing ?? new GalleryPhoto
            {
                Id = Guid.CreateVersion7(),
                GalleryId = gallery.Id,
                DriveFileId = file.Id,
                Position = next++,
                CreatedAt = now,
            };
            await store.WriteAsync(gallery.Id, photo.Id, processed, ct);
            photo.Md5 = md5;
            photo.FileName = file.Name.Length > 300 ? file.Name[..300] : file.Name;
            photo.Photographer = photographer;
            photo.Width = processed.Width;
            photo.Height = processed.Height;
            photo.UpdatedAt = now;
            if (existing is null)
            {
                db.GalleryPhotos.Add(photo);
                byDriveId[file.Id] = photo;
                added++;
            }
            else
            {
                updated++;
            }

            // Saved one by one: a long first sync keeps what it did if it stops half way.
            await db.SaveChangesAsync(ct);
        }

        gallery.LastSyncedAt = now;
        gallery.LastSyncError = failed.Count == 0 ? null : FailedText(failed);
        await db.SaveChangesAsync(ct);
        return new GallerySyncSummary(1, added, updated, removed, failed.Count);
    }

    /// <summary>
    /// The images of a gallery folder (no photographer) and of each of its subfolders (the subfolder's name is the
    /// photographer). Deeper folders are ignored. Sorted by photographer, then file name, so new photos keep that order.
    /// </summary>
    private async Task<List<(DriveImage File, string? Photographer)>> ListAsync(string folderId, CancellationToken ct)
    {
        var files = (await drive.ListImagesAsync(folderId, ct)).Select(f => (f, (string?)null)).ToList();
        foreach (var sub in await drive.ListFoldersAsync(folderId, ct))
        {
            var name = sub.Name.Trim();
            name = name.Length > 150 ? name[..150] : name;
            files.AddRange((await drive.ListImagesAsync(sub.Id, ct)).Select(f => (f, (string?)name)));
        }

        return files
            .OrderBy(f => f.Item2 ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(f => f.f.Name, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<ProcessedPhoto?> DownloadAsync(DriveImage file, CancellationToken ct)
    {
        var max = options.Value.MaxFileBytes;
        if (file.Size > max)
        {
            return null;
        }

        try
        {
            var data = await drive.DownloadAsync(file.Id, max, ct);
            return PhotoProcessor.Process(data);
        }
        catch (GoogleApiException ex)
        {
            LogFileFailed(ex, file.Id);
            return null;
        }
    }

    private static string FailedText(List<string> names)
    {
        var shown = string.Join(", ", names.Take(MaxNamesInError));
        var more = names.Count > MaxNamesInError ? $" y {names.Count - MaxNamesInError} más" : string.Empty;
        var text = $"No se han podido leer {names.Count} {(names.Count == 1 ? "foto" : "fotos")} ({shown}{more}). Súbelas en JPEG, PNG o WebP de menos de 40 MB.";
        return text.Length > 500 ? text[..500] : text;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Galleries synchronised: {Galleries} galleries, {Added} photos added, {Updated} updated, {Removed} removed, {Problems} problems")]
    private partial void LogSummary(int galleries, int added, int updated, int removed, int problems);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gallery {Slug}: its Drive folder could not be listed")]
    private partial void LogFolderFailed(Exception ex, string slug);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gallery photo {DriveFileId} could not be downloaded")]
    private partial void LogFileFailed(Exception ex, string driveFileId);
}
