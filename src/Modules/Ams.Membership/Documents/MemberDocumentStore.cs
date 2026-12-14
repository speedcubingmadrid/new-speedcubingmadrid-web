using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Documents;

/// <summary>Configuration section <c>MemberDocuments</c>.</summary>
internal sealed class MemberDocumentsOptions
{
    public const string SectionName = "MemberDocuments";

    /// <summary>
    /// Directory with the files and <c>manifest.json</c> (<c>/data/member-documents</c> in the containers). Empty: <c>App_Data/member-documents</c>
    /// under the working directory (git-ignored; local development). It must never be under a public or static folder.
    /// </summary>
    public string Path { get; set; } = string.Empty;
}

/// <summary>One document of the members' area, as the manifest stores it.</summary>
internal sealed record MemberDocument(
    Guid Id,
    string Title,
    string Category,
    DateOnly Date,
    string FileName,
    string StoredName,
    long Size,
    string ContentType,
    DateTimeOffset UploadedAt,
    string? UploadedBy);

/// <summary>
/// A link of the members' area to an external folder or file (the board keeps the minutes and accounts in Google Drive, D-068).
/// The URL is a capability ("anyone with the link"), so it is only ever returned to members and to the board.
/// </summary>
internal sealed record MemberLink(
    Guid Id,
    string Title,
    string Category,
    string Url,
    DateTimeOffset CreatedAt,
    string? CreatedBy);

/// <summary>
/// File-system store of the members' documents: files named <c>{id}.{ext}</c> plus <c>manifest.json</c>. Paths are built only from
/// server-generated names (<see cref="MemberDocument.StoredName"/>, checked to be a plain file name inside the root): nothing a client
/// sends ever becomes a path. The manifest is written atomically (temp file then rename) and all access is serialised.
/// </summary>
internal sealed partial class MemberDocumentStore(IOptions<MemberDocumentsOptions> options, ILogger<MemberDocumentStore> logger) : IDisposable
{
    public const string ManifestName = "manifest.json";
    public const string LinksName = "links.json";

    public static readonly string[] Categories = ["actas", "cuentas", "otros"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _root = ResolveRoot(options.Value.Path);

    public string Root => _root;

    public void Dispose() => _gate.Dispose();

    private string ManifestPath => System.IO.Path.Combine(_root, ManifestName);

    private string LinksPath => System.IO.Path.Combine(_root, LinksName);

    private static string ResolveRoot(string configured) =>
        System.IO.Path.GetFullPath(string.IsNullOrWhiteSpace(configured)
            ? System.IO.Path.Combine(Directory.GetCurrentDirectory(), "App_Data", "member-documents")
            : configured);

    /// <summary>A fresh path for an upload in progress (same directory as the final file, so the final move is a rename).</summary>
    public string NewUploadPath()
    {
        Directory.CreateDirectory(_root);
        return System.IO.Path.Combine(_root, $".upload-{Guid.NewGuid():N}.part");
    }

    public async Task<IReadOnlyList<MemberDocument>> ListAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await ReadAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemberDocument?> GetAsync(Guid id, CancellationToken ct) =>
        (await ListAsync(ct)).FirstOrDefault(d => d.Id == id);

    /// <summary>Moves the finished upload to its final name and records it. On any failure the temp file is removed.</summary>
    public async Task AddAsync(MemberDocument document, string uploadPath, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var target = PathOf(document) ?? throw new InvalidOperationException("Invalid stored name.");
            var list = (await ReadAsync(ct)).ToList();
            File.Move(uploadPath, target, overwrite: false);
            list.Add(document);
            try
            {
                await WriteAsync(list, ct);
            }
            catch
            {
                TryDelete(target);
                throw;
            }
        }
        catch
        {
            TryDelete(uploadPath);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemberDocument?> UpdateAsync(Guid id, string title, string category, DateOnly date, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = (await ReadAsync(ct)).ToList();
            var index = list.FindIndex(d => d.Id == id);
            if (index < 0)
            {
                return null;
            }

            list[index] = list[index] with { Title = title, Category = category, Date = date };
            await WriteAsync(list, ct);
            return list[index];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemberDocument?> DeleteAsync(Guid id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = (await ReadAsync(ct)).ToList();
            var found = list.FirstOrDefault(d => d.Id == id);
            if (found is null)
            {
                return null;
            }

            list.Remove(found);
            await WriteAsync(list, ct); // manifest first: a failure leaves the document listed and its file intact
            if (PathOf(found) is { } path)
            {
                TryDelete(path);
            }

            return found;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<MemberLink>> ListLinksAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await ReadListAsync<MemberLink>(LinksPath, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AddLinkAsync(MemberLink link, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = await ReadListAsync<MemberLink>(LinksPath, ct);
            list.Add(link);
            await WriteListAsync(LinksPath, list, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemberLink?> UpdateLinkAsync(Guid id, string title, string category, string url, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = await ReadListAsync<MemberLink>(LinksPath, ct);
            var index = list.FindIndex(l => l.Id == id);
            if (index < 0)
            {
                return null;
            }

            list[index] = list[index] with { Title = title, Category = category, Url = url };
            await WriteListAsync(LinksPath, list, ct);
            return list[index];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemberLink?> DeleteLinkAsync(Guid id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = await ReadListAsync<MemberLink>(LinksPath, ct);
            var found = list.FirstOrDefault(l => l.Id == id);
            if (found is null)
            {
                return null;
            }

            list.Remove(found);
            await WriteListAsync(LinksPath, list, ct);
            return found;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Opens the file of a manifest entry for reading, or null when the name is not a plain file name inside the root or the file is missing.</summary>
    public FileStream? OpenRead(MemberDocument document)
    {
        var path = PathOf(document);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    /// <summary>Full path of the stored file, only when <see cref="MemberDocument.StoredName"/> is a plain name that stays inside the root.</summary>
    internal string? PathOf(MemberDocument document)
    {
        var name = document.StoredName;
        if (string.IsNullOrEmpty(name) || name != System.IO.Path.GetFileName(name) || name.StartsWith('.') || name.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(_root, name));
        return full.StartsWith(_root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    private Task<List<MemberDocument>> ReadAsync(CancellationToken ct) => ReadListAsync<MemberDocument>(ManifestPath, ct);

    private Task WriteAsync(List<MemberDocument> list, CancellationToken ct) => WriteListAsync(ManifestPath, list, ct);

    private async Task<List<T>> ReadListAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        try
        {
            return await JsonSerializer.DeserializeAsync<List<T>>(stream, Json, ct) ?? [];
        }
        catch (JsonException ex)
        {
            LogCorruptManifest(ex);
            throw; // never overwrite a manifest we cannot read: the board can repair it from the backup
        }
    }

    private async Task WriteListAsync<T>(string path, List<T> list, CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        var temp = System.IO.Path.Combine(_root, $".manifest-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, list, Json, ct);
                await stream.FlushAsync(ct);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // best effort: a leftover temp or orphan file is harmless
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A member documents manifest (files or links) cannot be read")]
    private partial void LogCorruptManifest(Exception exception);
}
