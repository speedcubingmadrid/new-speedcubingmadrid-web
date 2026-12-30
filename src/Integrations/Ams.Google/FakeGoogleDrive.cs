using System.Collections.Concurrent;

namespace Ams.Google.Testing;

/// <summary>In-memory <see cref="IGoogleDrive"/> for tests: keeps every uploaded spreadsheet.</summary>
public sealed class FakeGoogleDrive : IGoogleDrive
{
    public ConcurrentQueue<(string FolderId, string Name, byte[] Xlsx)> Created { get; } = new();

    /// <summary>When true every call throws <see cref="GoogleApiException"/>.</summary>
    public bool Fail { get; set; }

    public Task<DriveFile> CreateSpreadsheetAsync(string folderId, string name, byte[] xlsx, CancellationToken cancellationToken = default)
    {
        if (Fail)
        {
            throw new GoogleApiException("Fake Google Drive: failure requested.");
        }

        Created.Enqueue((folderId, name, xlsx));
        var id = "sheet-" + Created.Count;
        return Task.FromResult(new DriveFile(id, $"https://docs.google.com/spreadsheets/d/{id}/edit"));
    }
}
