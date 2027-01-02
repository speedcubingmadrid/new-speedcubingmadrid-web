using Microsoft.Extensions.Options;

namespace Ams.Content.Galleries;

/// <summary>Section <c>Galleries</c>: where the web versions of the photos are kept.</summary>
internal sealed class GalleryOptions
{
    public const string SectionName = "Galleries";

    /// <summary>
    /// Folder of the WebP versions (volume <c>ams_galleries</c> at <c>/data/galleries</c>), outside every public folder: members
    /// get them through the API. Not backed up: everything comes back from Drive on the next sync (D-090).
    /// </summary>
    public string Path { get; set; } = "/data/galleries";

    /// <summary>Drive files larger than this are skipped (and reported in the panel).</summary>
    public long MaxFileBytes { get; set; } = 40 * 1024 * 1024;
}

/// <summary>The WebP files of the photos: <c>{Path}/{galleryId}/{photoId}-s.webp</c> and <c>-l.webp</c> (GUIDs only).</summary>
internal sealed class GalleryStore(IOptions<GalleryOptions> options)
{
    public const string Small = "s";
    public const string Large = "l";

    public async Task WriteAsync(Guid galleryId, Guid photoId, ProcessedPhoto photo, CancellationToken ct)
    {
        var folder = Folder(galleryId);
        Directory.CreateDirectory(folder);
        await WriteAtomicAsync(FilePath(galleryId, photoId, Small), photo.Small, ct);
        await WriteAtomicAsync(FilePath(galleryId, photoId, Large), photo.Large, ct);
    }

    /// <summary>The file of a size (<see cref="Small"/> or <see cref="Large"/>), or null when missing.</summary>
    public FileStream? OpenRead(Guid galleryId, Guid photoId, string size)
    {
        var path = FilePath(galleryId, photoId, size);
        return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true) : null;
    }

    public void DeletePhoto(Guid galleryId, Guid photoId)
    {
        File.Delete(FilePath(galleryId, photoId, Small));
        File.Delete(FilePath(galleryId, photoId, Large));
    }

    public void DeleteGallery(Guid galleryId)
    {
        var folder = Folder(galleryId);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private string Folder(Guid galleryId) => System.IO.Path.Combine(options.Value.Path, galleryId.ToString("N"));

    private string FilePath(Guid galleryId, Guid photoId, string size) =>
        System.IO.Path.Combine(Folder(galleryId), $"{photoId:N}-{(size == Large ? Large : Small)}.webp");

    private static async Task WriteAtomicAsync(string path, byte[] data, CancellationToken ct)
    {
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, data, ct);
        File.Move(temp, path, overwrite: true);
    }
}
