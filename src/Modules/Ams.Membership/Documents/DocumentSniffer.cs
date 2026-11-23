using System.IO.Compression;
using System.Text;

namespace Ams.Membership.Documents;

/// <summary>What a stored file really is, decided from its bytes (never from the name or the declared type the client sent).</summary>
internal sealed record DetectedType(string Extension, string ContentType);

/// <summary>Magic-byte detection of the allowed member-document types: PDF, PNG, JPEG, DOCX, XLSX, ODT and ODS.</summary>
internal static class DocumentSniffer
{
    public static readonly DetectedType Pdf = new("pdf", "application/pdf");
    public static readonly DetectedType Png = new("png", "image/png");
    public static readonly DetectedType Jpeg = new("jpg", "image/jpeg");
    public static readonly DetectedType Docx = new("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
    public static readonly DetectedType Xlsx = new("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    public static readonly DetectedType Odt = new("odt", "application/vnd.oasis.opendocument.text");
    public static readonly DetectedType Ods = new("ods", "application/vnd.oasis.opendocument.spreadsheet");

    private const int MaxZipEntries = 5000;

    /// <summary>The detected type of a seekable stream (position is reset), or null when it is not an allowed type.</summary>
    public static DetectedType? Detect(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        Span<byte> head = stackalloc byte[8];
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        head = head[..read];

        DetectedType? result = null;
        if (head.StartsWith("%PDF-"u8))
        {
            result = Pdf;
        }
        else if (head.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            result = Png;
        }
        else if (head.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }))
        {
            result = Jpeg;
        }
        else if (head.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }))
        {
            result = DetectZip(stream);
        }

        stream.Position = 0;
        return result;
    }

    /// <summary>Office Open XML and OpenDocument files are ZIP containers: only entry names (and the tiny ODF <c>mimetype</c> entry) are read, nothing is extracted.</summary>
    private static DetectedType? DetectZip(Stream stream)
    {
        try
        {
            stream.Position = 0;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > MaxZipEntries)
            {
                return null;
            }

            var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
            if (names.Contains("[Content_Types].xml"))
            {
                if (names.Contains("word/document.xml"))
                {
                    return Docx;
                }

                if (names.Contains("xl/workbook.xml"))
                {
                    return Xlsx;
                }

                return null;
            }

            if (zip.GetEntry("mimetype") is { Length: > 0 and < 200 } entry)
            {
                using var reader = new StreamReader(entry.Open(), Encoding.ASCII, false, 256);
                return reader.ReadToEnd().Trim() switch
                {
                    "application/vnd.oasis.opendocument.text" => Odt,
                    "application/vnd.oasis.opendocument.spreadsheet" => Ods,
                    _ => null,
                };
            }

            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
        {
            return null;
        }
    }
}
