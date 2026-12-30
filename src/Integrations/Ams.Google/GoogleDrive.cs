using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Ams.Google;

/// <summary>A file the web created in Drive.</summary>
public sealed record DriveFile(string Id, string Url);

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
