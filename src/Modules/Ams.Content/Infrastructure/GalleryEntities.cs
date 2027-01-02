namespace Ams.Content.Infrastructure;

/// <summary>
/// A photo gallery (content.galleries, phase 3, D-090): members only, fed from one subfolder of the Drive folder "Galerías".
/// Members see it once the board publishes it.
/// </summary>
internal sealed class Gallery
{
    public Guid Id { get; set; }

    /// <summary>URL part of <c>/galerias/{slug}</c>; fixed when created.</summary>
    public string Slug { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public DateOnly Date { get; set; }

    public string? Description { get; set; }

    /// <summary>Drive folder the photos come from (a subfolder of <c>Google:GalleriesFolderId</c>); one gallery per folder.</summary>
    public string DriveFolderId { get; set; } = string.Empty;

    /// <summary>Visible to members. New galleries start unpublished so photos can be hidden first.</summary>
    public bool Published { get; set; }

    public Guid? CoverPhotoId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? LastSyncedAt { get; set; }

    /// <summary>What went wrong in the last night's sync (folder gone, Drive unavailable, unreadable files); null when fine.</summary>
    public string? LastSyncError { get; set; }

    public List<GalleryPhoto> Photos { get; set; } = [];
}

/// <summary>A photo of a gallery (content.gallery_photos): the WebP versions live in <c>Galleries:Path</c>.</summary>
internal sealed class GalleryPhoto
{
    public Guid Id { get; set; }

    public Guid GalleryId { get; set; }

    public string DriveFileId { get; set; } = string.Empty;

    /// <summary>MD5 of the Drive file when it was processed: a different one means the file changed.</summary>
    public string Md5 { get; set; } = string.Empty;

    /// <summary>File name in Drive (panel only).</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Size of the large version.</summary>
    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>Order in the gallery (set in the panel; new photos go last, by file name).</summary>
    public int Position { get; set; }

    /// <summary>Hidden by the board (e.g. someone without photo consent): never shown to members.</summary>
    public bool Hidden { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
