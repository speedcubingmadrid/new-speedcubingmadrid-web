using Ams.Google;
using Ams.Membership.Domain;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Admin;

/// <summary>Where a sheet saved to Drive ended up.</summary>
internal sealed record DriveExportResponse(string Name, string Url);

/// <summary>
/// "Guardar en Drive" (phase 1): the member export and the VAT report as a Google Sheet in <see cref="GoogleOptions.ExportFolderId"/>
/// (a board-only folder of the shared drive). Same validation, audit and sensitive-data rules as the downloads; the workbook is
/// built as xlsx and Drive converts it.
/// </summary>
internal sealed class DriveExport(MemberExportService members, VatReportService vat, IGoogleDrive drive, IOptions<GoogleOptions> options, TimeProvider time)
{
    public const string Destination = "drive";

    public bool Enabled => options.Value.DriveExportEnabled;

    public async Task<AdminResult<DriveExportResponse>> MembersAsync(ExportBody body, AdminActor actor, CancellationToken ct)
    {
        if (!Enabled)
        {
            return NotConfigured();
        }

        var result = await members.PrepareAsync(body with { Format = "xlsx" }, actor, Destination, ct);
        if (result.Error is { } e)
        {
            return AdminResult<DriveExportResponse>.Fail(e.Status, e.Code, e.Title);
        }

        return await UploadAsync($"Socios {Stamp()}", stream => MemberExportService.WriteAsync(result.Value!, stream, ct), ct);
    }

    public async Task<AdminResult<DriveExportResponse>> VatAsync(VatExportBody body, AdminActor actor, CancellationToken ct)
    {
        if (!Enabled)
        {
            return NotConfigured();
        }

        var result = await vat.PrepareExportAsync(body with { Format = "xlsx" }, actor, Destination, ct);
        if (result.Error is { } e)
        {
            return AdminResult<DriveExportResponse>.Fail(e.Status, e.Code, e.Title);
        }

        var period = body.Quarter is { } q ? $"{body.Year} {q}T" : $"{body.Year}";
        return await UploadAsync($"Informe IVA {period} ({Stamp()})", stream => VatReportService.WriteAsync(result.Value!, stream, ct), ct);
    }

    private async Task<AdminResult<DriveExportResponse>> UploadAsync(string name, Func<Stream, Task> write, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await write(buffer);
        try
        {
            var file = await drive.CreateSpreadsheetAsync(options.Value.ExportFolderId!, name, buffer.ToArray(), ct);
            return AdminResult<DriveExportResponse>.Ok(new DriveExportResponse(name, file.Url));
        }
        catch (GoogleApiException)
        {
            return AdminResult<DriveExportResponse>.Fail(502, "drive_failed", "No se ha podido guardar en Drive. Prueba a descargar el archivo.");
        }
    }

    private string Stamp() => MadridTime.LocalOf(time.GetUtcNow()).ToString("yyyy-MM-dd HH.mm", System.Globalization.CultureInfo.InvariantCulture);

    private static AdminResult<DriveExportResponse> NotConfigured() =>
        AdminResult<DriveExportResponse>.Fail(409, "drive_not_configured", "Guardar en Drive no está configurado.");
}
