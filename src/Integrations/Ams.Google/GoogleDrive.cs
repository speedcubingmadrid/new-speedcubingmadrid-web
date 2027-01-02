using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Ams.Google;

/// <summary>A file the web created in Drive.</summary>
public sealed record DriveFile(string Id, string Url);

/// <summary>A folder of the shared drive (galleries: a subfolder of <see cref="GoogleOptions.GalleriesFolderId"/>).</summary>
public sealed record DriveFolder(string Id, string Name);

/// <summary>An image file of a Drive folder; <c>Md5</c> changes when its content does.</summary>
public sealed record DriveImage(string Id, string Name, string MimeType, string? Md5, long? Size);

/// <summary>
/// Drive uploads made by the service account as <see cref="GoogleOptions.AdminSubject"/> (scope <see cref="GoogleDrive.Scope"/>).
/// The subject must be a member of the shared drive that holds <see cref="GoogleOptions.ExportFolderId"/>.
/// </summary>
public interface IGoogleDrive
{
    /// <summary>
    /// Uploads an xlsx workbook into <paramref name="folderId"/> converted to a Google Sheet; returns its id and link.
    /// Throws <see cref="GoogleApiException"/> on any failure.
    /// </summary>
    Task<DriveFile> CreateSpreadsheetAsync(string folderId, string name, byte[] xlsx, CancellationToken cancellationToken = default);

    /// <summary>Subfolders of <paramref name="parentId"/> (not trashed), by name. Throws <see cref="GoogleApiException"/> on any failure.</summary>
    Task<IReadOnlyList<DriveFolder>> ListFoldersAsync(string parentId, CancellationToken cancellationToken = default);

    /// <summary>Image files directly inside <paramref name="folderId"/> (not trashed). Throws <see cref="GoogleApiException"/> on any failure.</summary>
    Task<IReadOnlyList<DriveImage>> ListImagesAsync(string folderId, CancellationToken cancellationToken = default);

    /// <summary>The content of a file, at most <paramref name="maxBytes"/>. Throws <see cref="GoogleApiException"/> on any failure or when larger.</summary>
    Task<byte[]> DownloadAsync(string fileId, long maxBytes, CancellationToken cancellationToken = default);
}

internal sealed class GoogleDrive(IHttpClientFactory httpClients, IGoogleAccessTokenSource tokens, IOptions<GoogleOptions> options) : IGoogleDrive
{
    /// <summary>Scope to add to the domain-wide delegation of the service account.</summary>
    public const string Scope = "https://www.googleapis.com/auth/drive";

    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string SheetType = "application/vnd.google-apps.spreadsheet";

    public async Task<DriveFile> CreateSpreadsheetAsync(string folderId, string name, byte[] xlsx, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(xlsx);

        var settings = options.Value;
        var token = await tokens.GetTokenAsync(settings.AdminSubject, Scope, cancellationToken).ConfigureAwait(false);
        var url = $"{settings.DriveBaseUrl.TrimEnd('/')}/upload/drive/v3/files?uploadType=multipart&supportsAllDrives=true&fields=id,webViewLink";

        // multipart/related: the metadata part, then the workbook. Drive converts it because the target mimeType is a Sheet.
        using var content = new MultipartContent("related");
        content.Add(JsonContent.Create(new { name, mimeType = SheetType, parents = new[] { folderId } }));
        var media = new ByteArrayContent(xlsx);
        media.Headers.ContentType = new MediaTypeHeaderValue(XlsxType);
        content.Add(media);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response;
        try
        {
            response = await httpClients.CreateClient(DriveHttpClientName).SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new GoogleApiException("Google Drive API unreachable.", e);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new GoogleApiException($"Google Drive API answered {(int)response.StatusCode} creating a spreadsheet.");
            }

            var created = await response.Content.ReadFromJsonAsync<CreatedFile>(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(created?.Id))
            {
                throw new GoogleApiException("Google Drive API returned no file id.");
            }

            return new DriveFile(created.Id, created.WebViewLink ?? $"https://docs.google.com/spreadsheets/d/{created.Id}/edit");
        }
    }

    public Task<IReadOnlyList<DriveFolder>> ListFoldersAsync(string parentId, CancellationToken cancellationToken = default) =>
        ListAsync(parentId, "mimeType = 'application/vnd.google-apps.folder'", f => new DriveFolder(f.Id!, f.Name ?? f.Id!), cancellationToken);

    public Task<IReadOnlyList<DriveImage>> ListImagesAsync(string folderId, CancellationToken cancellationToken = default) =>
        ListAsync(
            folderId,
            "mimeType contains 'image/'",
            f => new DriveImage(f.Id!, f.Name ?? f.Id!, f.MimeType ?? string.Empty, f.Md5Checksum, long.TryParse(f.Size, out var s) ? s : null),
            cancellationToken);

    public async Task<byte[]> DownloadAsync(string fileId, long maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        var url = $"{options.Value.DriveBaseUrl.TrimEnd('/')}/drive/v3/files/{Uri.EscapeDataString(fileId)}?alt=media&supportsAllDrives=true";
        using var response = await SendAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new GoogleApiException($"Google Drive API answered {(int)response.StatusCode} downloading a file.");
        }

        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new GoogleApiException("Drive file too large.");
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    throw new GoogleApiException("Drive file too large.");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }

    private async Task<IReadOnlyList<T>> ListAsync<T>(string parentId, string filter, Func<ListedFile, T> map, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentId);
        if (parentId.Contains('\'', StringComparison.Ordinal) || parentId.Contains('\\', StringComparison.Ordinal))
        {
            throw new GoogleApiException("Invalid Drive folder id.");
        }

        var q = Uri.EscapeDataString($"'{parentId}' in parents and trashed = false and {filter}");
        var items = new List<T>();
        string? page = null;
        do
        {
            var url = $"{options.Value.DriveBaseUrl.TrimEnd('/')}/drive/v3/files?q={q}&supportsAllDrives=true&includeItemsFromAllDrives=true"
                + "&orderBy=name&pageSize=1000&fields=nextPageToken,files(id,name,mimeType,md5Checksum,size)"
                + (page is null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(page));
            using var response = await SendAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new GoogleApiException($"Google Drive API answered {(int)response.StatusCode} listing a folder.");
            }

            var list = await response.Content.ReadFromJsonAsync<FileList>(cancellationToken).ConfigureAwait(false);
            items.AddRange((list?.Files ?? []).Where(f => !string.IsNullOrEmpty(f.Id)).Select(map));
            page = list?.NextPageToken;
        }
        while (!string.IsNullOrEmpty(page));

        return items;
    }

    private async Task<HttpResponseMessage> SendAsync(string url, HttpCompletionOption completion, CancellationToken cancellationToken)
    {
        var token = await tokens.GetTokenAsync(options.Value.AdminSubject, Scope, cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            return await httpClients.CreateClient(DriveHttpClientName).SendAsync(request, completion, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new GoogleApiException("Google Drive API unreachable.", e);
        }
    }

    private sealed class FileList
    {
        [JsonPropertyName("files")]
        public List<ListedFile>? Files { get; set; }

        [JsonPropertyName("nextPageToken")]
        public string? NextPageToken { get; set; }
    }

    private sealed class ListedFile
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("mimeType")]
        public string? MimeType { get; set; }

        [JsonPropertyName("md5Checksum")]
        public string? Md5Checksum { get; set; }

        [JsonPropertyName("size")]
        public string? Size { get; set; }
    }

    /// <summary>Own client: a conversion upload can take longer than the 10 s of the Directory/Gmail client.</summary>
    public const string DriveHttpClientName = "google-drive";

    private sealed class CreatedFile
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("webViewLink")]
        public string? WebViewLink { get; set; }
    }
}
