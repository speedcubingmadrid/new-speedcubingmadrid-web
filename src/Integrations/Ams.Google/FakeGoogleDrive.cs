using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Ams.Google.Testing;

/// <summary>In-memory <see cref="IGoogleDrive"/> for tests: keeps every uploaded spreadsheet and serves folders and images.</summary>
public sealed class FakeGoogleDrive : IGoogleDrive
{
    private readonly ConcurrentDictionary<string, (string Parent, string Name)> _folders = new();
    private readonly ConcurrentDictionary<string, (string Folder, string Name, string MimeType, byte[] Content)> _files = new();

    public ConcurrentQueue<(string FolderId, string Name, byte[] Xlsx)> Created { get; } = new();

    /// <summary>File ids downloaded, in order.</summary>
    public ConcurrentQueue<string> Downloads { get; } = new();

    /// <summary>When true every call throws <see cref="GoogleApiException"/>.</summary>
    public bool Fail { get; set; }

    public void AddFolder(string parentId, string id, string name) => _folders[id] = (parentId, name);

    /// <summary>Adds or replaces an image file (its MD5 follows the content, as in Drive).</summary>
    public void PutImage(string folderId, string id, string name, byte[] content, string mimeType = "image/jpeg") =>
        _files[id] = (folderId, name, mimeType, content);

    public void DeleteFile(string id) => _files.TryRemove(id, out _);

    public Task<DriveFile> CreateSpreadsheetAsync(string folderId, string name, byte[] xlsx, CancellationToken cancellationToken = default)
    {
        ThrowIfFailing();
        Created.Enqueue((folderId, name, xlsx));
        var id = "sheet-" + Created.Count;
        return Task.FromResult(new DriveFile(id, $"https://docs.google.com/spreadsheets/d/{id}/edit"));
    }

    public Task<IReadOnlyList<DriveFolder>> ListFoldersAsync(string parentId, CancellationToken cancellationToken = default)
    {
        ThrowIfFailing();
        IReadOnlyList<DriveFolder> list = _folders
            .Where(f => f.Value.Parent == parentId)
            .Select(f => new DriveFolder(f.Key, f.Value.Name))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(list);
    }

    public Task<IReadOnlyList<DriveImage>> ListImagesAsync(string folderId, CancellationToken cancellationToken = default)
    {
        ThrowIfFailing();
        IReadOnlyList<DriveImage> list = _files
            .Where(f => f.Value.Folder == folderId)
            .Select(f => new DriveImage(
                f.Key,
                f.Value.Name,
                f.Value.MimeType,
#pragma warning disable CA5351 // Same checksum Drive reports (md5Checksum); not used for security.
                Convert.ToHexStringLower(MD5.HashData(f.Value.Content)),
#pragma warning restore CA5351
                f.Value.Content.LongLength))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(list);
    }

    public Task<byte[]> DownloadAsync(string fileId, long maxBytes, CancellationToken cancellationToken = default)
    {
        ThrowIfFailing();
        if (!_files.TryGetValue(fileId, out var file))
        {
            throw new GoogleApiException("Fake Google Drive: no such file.");
        }

        if (file.Content.LongLength > maxBytes)
        {
            throw new GoogleApiException("Drive file too large.");
        }

        Downloads.Enqueue(fileId);
        return Task.FromResult(file.Content);
    }

    private void ThrowIfFailing()
    {
        if (Fail)
        {
            throw new GoogleApiException("Fake Google Drive: failure requested.");
        }
    }
}
