using System.Globalization;
using System.Text;
using Ams.Membership.Infrastructure;
using Ams.Membership.Status;
using Ams.SharedKernel.Auditing;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace Ams.Membership.Admin;

internal sealed record ExportColumn(string Key, string Header, bool Sensitive);

/// <summary>A validated export: what to write, ready to stream.</summary>
internal sealed record ExportPlan(
    string Format,
    IReadOnlyList<ExportColumn> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    MemberFilter Filter,
    bool IncludeSensitive,
    string AdminEmail,
    DateTimeOffset GeneratedAt)
{
    public string ContentType => Format == "xlsx" ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "text/csv; charset=utf-8";

    public string FileName => $"socios-{GeneratedAt:yyyyMMdd-HHmm}.{Format}";
}

/// <summary>
/// Member export (xlsx through ClosedXML, or CSV). Sensitive columns (NIF, phone, guardian data) only with
/// <c>includeSensitive</c> and a reason; the audit row lists the columns and the filters, never the values.
/// </summary>
internal sealed class MemberExportService(MemberDirectory directory, MembershipDbContext db, IAuditLog audit, ISensitiveAccessLog sensitiveLog, TimeProvider time)
{
    public static readonly IReadOnlyList<ExportColumn> Catalog =
    [
        new("firstName", "Nombre", false),
        new("lastName", "Apellidos", false),
        new("username", "Usuario", false),
        new("email", "Correo", false),
        new("wcaId", "WCA ID", false),
        new("state", "Estado", false),
        new("memberSince", "Socio desde", false),
        new("memberUntil", "Socio hasta", false),
        new("renewsAutomatically", "Renovación automática", false),
        new("isMinor", "Menor", false),
        new("age", "Edad", false),
        new("origin", "Origen", false),
        new("level", "Nivel", false),
        new("nif", "NIF", true),
        new("phone", "Teléfono", true),
        new("guardianName", "Tutor: nombre", true),
        new("guardianNif", "Tutor: NIF", true),
        new("guardianEmail", "Tutor: correo", true),
        new("guardianPhone", "Tutor: teléfono", true),
    ];

    public const int ReasonMin = 3;
    public const int ReasonMax = 200;

    /// <summary>Validates the request, runs the query and writes the audit (before any byte is streamed).</summary>
    public async Task<AdminResult<ExportPlan>> PrepareAsync(ExportBody body, AdminActor actor, string destination, CancellationToken ct)
    {
        var format = body.Format?.Trim().ToLowerInvariant();
        if (format is not ("xlsx" or "csv"))
        {
            return AdminResult<ExportPlan>.Fail(400, "format_invalid", "El formato debe ser xlsx o csv.");
        }

        var requested = body.Columns is { Length: > 0 } c ? c.Select(x => x?.Trim() ?? string.Empty).Distinct().ToList() : [.. Catalog.Where(x => !x.Sensitive).Select(x => x.Key)];
        var columns = new List<ExportColumn>();
        foreach (var key in requested)
        {
            var column = Catalog.FirstOrDefault(x => x.Key == key);
            if (column is null)
            {
                return AdminResult<ExportPlan>.Fail(400, "column_unknown", "Hay una columna que no existe.");
            }

            columns.Add(column);
        }

        var sensitive = columns.Any(x => x.Sensitive);
        if (sensitive && !body.IncludeSensitive)
        {
            return AdminResult<ExportPlan>.Fail(400, "sensitive_not_allowed", "Las columnas sensibles requieren marcar «incluir datos sensibles».");
        }

        var reason = body.Reason?.Trim();
        if (body.IncludeSensitive && sensitive && (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax))
        {
            return AdminResult<ExportPlan>.Fail(400, "reason_required", "Indica el motivo (entre 3 y 200 caracteres).");
        }

        var filterError = AdminFilters.Validate(body.State, body.Origin);
        if (filterError is not null)
        {
            return AdminResult<ExportPlan>.Fail(400, filterError, "Filtro no válido.");
        }

        var filter = new MemberFilter(body.State, body.Origin, body.Minor, body.JoinedFrom, body.JoinedTo, body.Q);
        var found = await directory.QueryAsync(filter, ct);

        var members = sensitive
            ? await LoadMembersAsync([.. found.Select(f => f.Row.AccountId)], ct)
            : [];

        var rows = new List<IReadOnlyList<object?>>(found.Count);
        foreach (var (row, person) in found)
        {
            members.TryGetValue(row.AccountId, out var member);
            rows.Add([.. columns.Select(col => col.Key switch
            {
                "firstName" => person.FirstName,
                "lastName" => person.LastName,
                "username" => person.Username,
                "email" => person.Email,
                "wcaId" => person.WcaId,
                "state" => StateLabel(row.State),
                "memberSince" => (object)row.MemberSince,
                "memberUntil" => row.MemberUntil,
                "renewsAutomatically" => row.RenewsAutomatically ? "Sí" : "No",
                "isMinor" => person.Age is null ? null : person.Age.IsMinor ? "Sí" : "No",
                "age" => person.Age?.Age,
                "origin" => OriginLabel(row.Origin),
                "level" => row.Level,
                "nif" => member?.Nif,
                "phone" => member?.Phone,
                "guardianName" => member?.GuardianName,
                "guardianNif" => member?.GuardianNif,
                "guardianEmail" => member?.GuardianEmail,
                "guardianPhone" => member?.GuardianPhone,
                _ => null,
            })]);
        }

        var generatedAt = time.GetUtcNow();
        var adminEmail = actor.Email ?? "desconocido";
        await audit.RecordAsync(
            "members.exported",
            "member_export",
            null,
            new
            {
                format,
                destination,
                columns = columns.Select(x => x.Key).ToArray(),
                includeSensitive = sensitive,
                rows = rows.Count,
                filter = new { filter.State, filter.Origin, filter.Minor, filter.JoinedFrom, filter.JoinedTo, hasQuery = !string.IsNullOrWhiteSpace(filter.Q) },
                reason = sensitive ? reason : null,
            },
            ct);
        if (sensitive)
        {
            await sensitiveLog.ViewedAsync("member_export", "all", $"{reason} [{string.Join(',', columns.Where(x => x.Sensitive).Select(x => x.Key))}; {rows.Count} filas]", ct);
        }

        return AdminResult<ExportPlan>.Ok(new ExportPlan(format, columns, rows, filter, sensitive, adminEmail, generatedAt));
    }

    private async Task<Dictionary<Guid, Member>> LoadMembersAsync(Guid[] ids, CancellationToken ct) =>
        await db.Members.AsNoTracking().Where(m => ids.Contains(m.AccountId)).ToDictionaryAsync(m => m.AccountId, ct);

    public static Task WriteAsync(ExportPlan plan, Stream output, CancellationToken ct) =>
        plan.Format == "xlsx" ? WriteXlsxAsync(plan, output, ct) : WriteCsvAsync(plan, output, ct);

    private static async Task WriteCsvAsync(ExportPlan plan, Stream output, CancellationToken ct)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true) { NewLine = "\r\n" };
        // Metadata first, as comment lines: spreadsheet programs show them as rows, scripts skip lines starting with '#'.
        foreach (var (label, value) in Metadata(plan))
        {
            await writer.WriteLineAsync($"# {label}: {value}");
        }

        await writer.WriteLineAsync(string.Join(';', plan.Columns.Select(c => Csv(c.Header))));
        foreach (var row in plan.Rows)
        {
            ct.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(string.Join(';', row.Select(v => Csv(Render(v)))));
        }

        await writer.FlushAsync(ct);
    }

    private static async Task WriteXlsxAsync(ExportPlan plan, Stream output, CancellationToken ct)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Socios");
        for (var c = 0; c < plan.Columns.Count; c++)
        {
            sheet.Cell(1, c + 1).SetValue(plan.Columns[c].Header);
        }

        sheet.Row(1).Style.Font.Bold = true;
        for (var r = 0; r < plan.Rows.Count; r++)
        {
            var row = plan.Rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var cell = sheet.Cell(r + 2, c + 1);
                switch (row[c])
                {
                    case null:
                        break;
                    case DateOnly date:
                        cell.SetValue(date.ToDateTime(TimeOnly.MinValue));
                        cell.Style.DateFormat.Format = "dd/mm/yyyy";
                        break;
                    case int number:
                        cell.SetValue(number);
                        break;
                    default:
                        cell.SetValue(Sanitize(Render(row[c])));
                        break;
                }
            }
        }

        if (plan.Rows.Count > 0)
        {
            sheet.Range(1, 1, plan.Rows.Count + 1, plan.Columns.Count).SetAutoFilter();
        }

        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(1, Math.Min(plan.Rows.Count + 1, 200));

        var meta = workbook.Worksheets.Add("Metadatos");
        var line = 1;
        foreach (var (label, value) in Metadata(plan))
        {
            meta.Cell(line, 1).SetValue(label).Style.Font.Bold = true;
            meta.Cell(line, 2).SetValue(Sanitize(value));
            line++;
        }

        meta.Columns().AdjustToContents();

        ct.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        workbook.SaveAs(buffer);
        buffer.Position = 0;
        await buffer.CopyToAsync(output, ct);
    }

    private static IEnumerable<(string Label, string Value)> Metadata(ExportPlan plan)
    {
        yield return ("Generado", plan.GeneratedAt.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture));
        yield return ("Por", plan.AdminEmail);
        yield return ("Filas", plan.Rows.Count.ToString(CultureInfo.InvariantCulture));
        yield return ("Columnas", string.Join(", ", plan.Columns.Select(c => c.Header)));
        yield return ("Datos sensibles", plan.IncludeSensitive ? "Sí" : "No");
        yield return ("Filtros", FilterText(plan.Filter));
    }

    private static string FilterText(MemberFilter f)
    {
        var parts = new List<string>();
        if (f.State is not null)
        {
            parts.Add("estado=" + f.State);
        }

        if (f.Origin is not null)
        {
            parts.Add("origen=" + f.Origin);
        }

        if (f.Minor is { } minor)
        {
            parts.Add("menor=" + (minor ? "sí" : "no"));
        }

        if (f.JoinedFrom is { } from)
        {
            parts.Add("desde=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (f.JoinedTo is { } to)
        {
            parts.Add("hasta=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(f.Q))
        {
            parts.Add("búsqueda de texto");
        }

        return parts.Count == 0 ? "ninguno" : string.Join("; ", parts);
    }

    private static string Render(object? value) => value switch
    {
        null => string.Empty,
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>Spreadsheet formula injection: a text cell that starts with = + - @ (or a control char) is prefixed with an apostrophe.</summary>
    internal static string Sanitize(string value) =>
        value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;

    internal static string Csv(string value)
    {
        var safe = Sanitize(value);
        return safe.AsSpan().IndexOfAny(";\"\r\n") >= 0 ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }

    private static string StateLabel(Domain.MembershipState state) => state switch
    {
        Domain.MembershipState.Member => "Socio",
        Domain.MembershipState.ScheduledCancellation => "Baja programada",
        Domain.MembershipState.PaymentPending => "Pago pendiente",
        _ => "Caducado",
    };

    private static string OriginLabel(string origin) => origin switch
    {
        "stripe" => "Stripe",
        "manual" => "Manual",
        _ => "Migrado",
    };
}
