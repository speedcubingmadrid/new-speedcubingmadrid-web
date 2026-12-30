using System.Globalization;
using System.Text;
using Ams.Identity.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.SharedKernel.Auditing;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Admin;

/// <summary>Configuration section <c>Reports</c>.</summary>
internal sealed class ReportOptions
{
    public const string SectionName = "Reports";

    /// <summary>
    /// VAT rate in percent applied to payments that carry no Stripe tax rate (<c>Reports:VatRatePercent</c>). Default 0: the
    /// board treats the fee as VAT-exempt (2026-12-12); treasury or the accountant confirms any other value.
    /// </summary>
    public decimal VatRatePercent { get; set; }
}

/// <summary>One line of the VAT report: a charge (paid in the period) or a refund (refunded in the period, negative amounts).</summary>
internal sealed record VatReportRow(
    Guid PaymentId,
    string Type,
    DateOnly Date,
    string Kind,
    string Source,
    string? Method,
    string? Receipt,
    string? PayerName,
    string? MemberName,
    decimal Gross,
    decimal Base,
    decimal VatRate,
    decimal Vat,
    decimal StripeFee,
    decimal Net,
    decimal RefundedTotal,
    string Currency);

/// <summary>Totals of one quarter, or of the whole requested period (<c>Period</c> = <c>total</c>).</summary>
internal sealed record VatReportTotals(string Period, int Charges, int Refunds, decimal Gross, decimal Base, decimal Vat, decimal StripeFee, decimal Net);

internal sealed record VatReportResponse(int Year, int? Quarter, decimal ConfiguredVatRate, IReadOnlyList<VatReportRow> Rows, IReadOnlyList<VatReportTotals> Totals);

internal sealed record VatExportBody(int Year = 0, int? Quarter = null, string? Format = null, bool IncludeNif = false, string? Reason = null);

/// <summary>A validated VAT export, ready to stream.</summary>
internal sealed record VatExportPlan(string Format, VatReportResponse Report, IReadOnlyDictionary<Guid, string?> Nifs, bool IncludeNif, string AdminEmail, DateTimeOffset GeneratedAt)
{
    public string ContentType => Format == "xlsx" ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "text/csv; charset=utf-8";

    public string FileName => $"informe-iva-{Report.Year}{(Report.Quarter is { } q ? $"-{q}T" : string.Empty)}.{Format}";
}

/// <summary>
/// Phase 1 VAT report (<c>GET /api/admin/reports/vat</c>): every non-failed payment paid in the period, plus every refund
/// whose <c>refunded_at</c> falls in it, with base, VAT, Stripe fee and net, and totals per quarter. Periods follow the Madrid
/// calendar. The VAT of a payment is Stripe's when Stripe computed one, otherwise the configured rate on a tax-inclusive
/// price. The payer NIF only appears in the export, with a reason (sensitive, audited).
/// </summary>
internal sealed class VatReportService(MembershipDbContext db, IIdentityApi identity, IAuditLog audit, ISensitiveAccessLog sensitiveLog, IOptions<ReportOptions> options, TimeProvider time)
{
    public const string Charge = "charge";
    public const string Refund = "refund";
    public const string ExportedAction = "reports.vat_exported";

    public static string? Validate(int year, int? quarter) =>
        year is < 2000 or > 2100 ? "year_invalid" : quarter is not null and not (>= 1 and <= 4) ? "quarter_invalid" : null;

    public async Task<VatReportResponse> BuildAsync(int year, int? quarter, CancellationToken ct) =>
        (await LoadAsync(year, quarter, ct)).Report;

    public async Task<AdminResult<VatExportPlan>> PrepareExportAsync(VatExportBody body, AdminActor actor, string destination, CancellationToken ct)
    {
        var format = body.Format?.Trim().ToLowerInvariant();
        if (format is not ("xlsx" or "csv"))
        {
            return AdminResult<VatExportPlan>.Fail(400, "format_invalid", "El formato debe ser xlsx o csv.");
        }

        if (Validate(body.Year, body.Quarter) is { } error)
        {
            return AdminResult<VatExportPlan>.Fail(400, error, "Periodo no válido.");
        }

        var reason = body.Reason?.Trim();
        if (body.IncludeNif && (reason is null || reason.Length < MemberExportService.ReasonMin || reason.Length > MemberExportService.ReasonMax))
        {
            return AdminResult<VatExportPlan>.Fail(400, "reason_required", "Indica el motivo (entre 3 y 200 caracteres).");
        }

        var (report, payments) = await LoadAsync(body.Year, body.Quarter, ct);
        var nifs = body.IncludeNif ? await PayerNifsAsync(payments, ct) : new Dictionary<Guid, string?>();

        await audit.RecordAsync(
            ExportedAction,
            "vat_report",
            null,
            new { format, destination, year = body.Year, quarter = body.Quarter, includeNif = body.IncludeNif, rows = report.Rows.Count, reason = body.IncludeNif ? reason : null },
            ct);
        if (body.IncludeNif)
        {
            await sensitiveLog.ViewedAsync("vat_report", $"{body.Year}{(body.Quarter is { } q ? $"-{q}T" : string.Empty)}", $"{reason} [payer_nif; {report.Rows.Count} filas]", ct);
        }

        return AdminResult<VatExportPlan>.Ok(new VatExportPlan(format, report, nifs, body.IncludeNif, actor.Email ?? "desconocido", time.GetUtcNow()));
    }

    private async Task<(VatReportResponse Report, IReadOnlyList<Payment> Payments)> LoadAsync(int year, int? quarter, CancellationToken ct)
    {
        var (from, to) = Range(year, quarter);
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.Status != BillingValues.PaymentFailed
                && ((p.PaidAt >= from && p.PaidAt < to) || (p.RefundedAt != null && p.RefundedAt >= from && p.RefundedAt < to)))
            .OrderBy(p => p.PaidAt)
            .ToListAsync(ct);

        var ids = payments.Select(p => p.AccountId).Concat(payments.Where(p => p.PaidByAccountId != null).Select(p => p.PaidByAccountId!.Value)).Distinct().ToList();
        var people = ids.Count == 0 ? new Dictionary<Guid, PersonSummary>() : await identity.GetPeopleAsync(ids, ct);

        var rate = options.Value.VatRatePercent;
        var rows = new List<VatReportRow>();
        foreach (var p in payments)
        {
            var (vatRate, vat) = VatOf(p, rate);
            var member = NameOf(people, p.AccountId);
            var payer = p.PayerName ?? NameOf(people, p.PaidByAccountId ?? p.AccountId);
            if (p.PaidAt >= from && p.PaidAt < to)
            {
                rows.Add(new VatReportRow(
                    p.Id, Charge, MadridTime.DateOf(p.PaidAt), p.Kind, p.Source, p.Method, p.ReceiptNumber, payer, member,
                    p.AmountGross, p.AmountGross - vat, vatRate, vat, p.StripeFee, p.AmountNet, p.RefundedAmount, p.Currency));
            }

            if (p.RefundedAt is { } refundedAt && refundedAt >= from && refundedAt < to && p.RefundedAmount > 0m)
            {
                // The refunded share of the VAT; Stripe keeps its fee on refunds, so the fee is not given back.
                var refundVat = p.AmountGross == 0m ? 0m : Math.Round(vat * p.RefundedAmount / p.AmountGross, 2, MidpointRounding.AwayFromZero);
                rows.Add(new VatReportRow(
                    p.Id, Refund, MadridTime.DateOf(refundedAt), p.Kind, p.Source, p.Method, p.ReceiptNumber, payer, member,
                    -p.RefundedAmount, -(p.RefundedAmount - refundVat), vatRate, -refundVat, 0m, -p.RefundedAmount, p.RefundedAmount, p.Currency));
            }
        }

        rows.Sort((a, b) => a.Date != b.Date ? a.Date.CompareTo(b.Date) : string.CompareOrdinal(a.Type, b.Type));
        return (new VatReportResponse(year, quarter, rate, rows, Totals(rows, quarter)), payments);
    }

    /// <summary>Stripe's tax when it computed one; otherwise the configured rate on a tax-inclusive gross amount.</summary>
    internal static (decimal Rate, decimal Vat) VatOf(Payment p, decimal configuredRate)
    {
        if (p.TaxRate is { } stripeRate)
        {
            return (stripeRate, p.TaxAmount);
        }

        return configuredRate <= 0m
            ? (0m, 0m)
            : (configuredRate, Math.Round(p.AmountGross * configuredRate / (100m + configuredRate), 2, MidpointRounding.AwayFromZero));
    }

    internal static IReadOnlyList<VatReportTotals> Totals(IReadOnlyList<VatReportRow> rows, int? quarter)
    {
        var result = new List<VatReportTotals>();
        if (quarter is null)
        {
            for (var q = 1; q <= 4; q++)
            {
                result.Add(Sum($"{q}T", rows.Where(r => QuarterOf(r.Date) == q)));
            }
        }

        result.Add(Sum("total", rows));
        return result;
    }

    private static VatReportTotals Sum(string period, IEnumerable<VatReportRow> rows)
    {
        var list = rows.ToList();
        return new VatReportTotals(
            period,
            list.Count(r => r.Type == Charge),
            list.Count(r => r.Type == Refund),
            list.Sum(r => r.Gross),
            list.Sum(r => r.Base),
            list.Sum(r => r.Vat),
            list.Sum(r => r.StripeFee),
            list.Sum(r => r.Net));
    }

    private static int QuarterOf(DateOnly date) => ((date.Month - 1) / 3) + 1;

    /// <summary>The period as UTC instants: [start, end) of the Madrid calendar year or quarter.</summary>
    internal static (DateTimeOffset From, DateTimeOffset To) Range(int year, int? quarter)
    {
        var first = quarter is { } q ? new DateOnly(year, ((q - 1) * 3) + 1, 1) : new DateOnly(year, 1, 1);
        var last = quarter is null ? first.AddYears(1) : first.AddMonths(3);
        return (MadridTime.StartOfDay(first), MadridTime.StartOfDay(last));
    }

    private static string? NameOf(IReadOnlyDictionary<Guid, PersonSummary> people, Guid id) =>
        people.TryGetValue(id, out var p) ? $"{p.FirstName} {p.LastName}".Trim() : null;

    /// <summary>
    /// Payer NIF: the one Stripe collected, otherwise the one on file — the guardian's own NIF (or the guardian NIF of the
    /// member's file) when a guardian paid, the member's NIF when they paid themselves.
    /// </summary>
    private async Task<Dictionary<Guid, string?>> PayerNifsAsync(IReadOnlyList<Payment> payments, CancellationToken ct)
    {
        var ids = payments.Select(p => p.AccountId).Concat(payments.Where(p => p.PaidByAccountId != null).Select(p => p.PaidByAccountId!.Value)).Distinct().ToList();
        var members = await db.Members.AsNoTracking().Where(m => ids.Contains(m.AccountId)).ToDictionaryAsync(m => m.AccountId, ct);
        var result = new Dictionary<Guid, string?>();
        foreach (var p in payments)
        {
            members.TryGetValue(p.AccountId, out var member);
            result[p.Id] = p.PayerNif
                ?? (p.PaidByAccountId is { } payer
                    ? (members.TryGetValue(payer, out var guardian) ? guardian.Nif : null) ?? member?.GuardianNif
                    : member?.Nif);
        }

        return result;
    }

    // ---- writing ----

    private static readonly string[] Headers =
        ["Fecha", "Tipo", "Concepto", "Origen", "Recibo", "Pagador", "NIF pagador", "Socio", "Importe", "Base imponible", "Tipo IVA (%)", "IVA", "Comisión Stripe", "Neto", "Reembolsado (total)", "Moneda"];

    public static Task WriteAsync(VatExportPlan plan, Stream output, CancellationToken ct) =>
        plan.Format == "xlsx" ? WriteXlsxAsync(plan, output, ct) : WriteCsvAsync(plan, output, ct);

    private static IEnumerable<string> HeadersOf(VatExportPlan plan) => plan.IncludeNif ? Headers : Headers.Where(h => h != "NIF pagador");

    private static List<object?> Values(VatExportPlan plan, VatReportRow r)
    {
        List<object?> values =
        [
            r.Date, r.Type == Charge ? "Cobro" : "Reembolso", KindLabel(r.Kind), SourceLabel(r.Source, r.Method), r.Receipt, r.PayerName,
        ];
        if (plan.IncludeNif)
        {
            values.Add(plan.Nifs.TryGetValue(r.PaymentId, out var nif) ? nif : null);
        }

        values.AddRange([r.MemberName, r.Gross, r.Base, r.VatRate, r.Vat, r.StripeFee, r.Net, r.RefundedTotal, r.Currency.ToUpperInvariant()]);
        return values;
    }

    private static async Task WriteCsvAsync(VatExportPlan plan, Stream output, CancellationToken ct)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true) { NewLine = "\r\n" };
        foreach (var (label, value) in Metadata(plan))
        {
            await writer.WriteLineAsync($"# {label}: {value}");
        }

        await writer.WriteLineAsync(string.Join(';', HeadersOf(plan).Select(MemberExportService.Csv)));
        foreach (var row in plan.Report.Rows)
        {
            ct.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(string.Join(';', Values(plan, row).Select(v => MemberExportService.Csv(Render(v)))));
        }

        await writer.WriteLineAsync();
        await writer.WriteLineAsync(string.Join(';', TotalHeaders.Select(MemberExportService.Csv)));
        foreach (var t in plan.Report.Totals)
        {
            await writer.WriteLineAsync(string.Join(';', TotalValues(t).Select(v => MemberExportService.Csv(Render(v)))));
        }

        await writer.FlushAsync(ct);
    }

    private static readonly string[] TotalHeaders = ["Periodo", "Cobros", "Reembolsos", "Importe", "Base imponible", "IVA", "Comisión Stripe", "Neto"];

    private static object?[] TotalValues(VatReportTotals t) =>
        [t.Period == "total" ? "Total" : t.Period, t.Charges, t.Refunds, t.Gross, t.Base, t.Vat, t.StripeFee, t.Net];

    private static async Task WriteXlsxAsync(VatExportPlan plan, Stream output, CancellationToken ct)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Movimientos");
        WriteTable(sheet, [.. HeadersOf(plan)], [.. plan.Report.Rows.Select(r => Values(plan, r))]);
        var totals = workbook.Worksheets.Add("Totales");
        WriteTable(totals, TotalHeaders, [.. plan.Report.Totals.Select(t => TotalValues(t).ToList())]);

        var meta = workbook.Worksheets.Add("Metadatos");
        var line = 1;
        foreach (var (label, value) in Metadata(plan))
        {
            meta.Cell(line, 1).SetValue(label).Style.Font.Bold = true;
            meta.Cell(line, 2).SetValue(MemberExportService.Sanitize(value));
            line++;
        }

        meta.Columns().AdjustToContents();
        ct.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        workbook.SaveAs(buffer);
        buffer.Position = 0;
        await buffer.CopyToAsync(output, ct);
    }

    private static void WriteTable(IXLWorksheet sheet, string[] headers, List<object?>[] rows)
    {
        for (var c = 0; c < headers.Length; c++)
        {
            sheet.Cell(1, c + 1).SetValue(headers[c]);
        }

        sheet.Row(1).Style.Font.Bold = true;
        for (var r = 0; r < rows.Length; r++)
        {
            for (var c = 0; c < rows[r].Count; c++)
            {
                var cell = sheet.Cell(r + 2, c + 1);
                switch (rows[r][c])
                {
                    case null:
                        break;
                    case DateOnly date:
                        cell.SetValue(date.ToDateTime(TimeOnly.MinValue));
                        cell.Style.DateFormat.Format = "dd/mm/yyyy";
                        break;
                    case decimal amount:
                        cell.SetValue(amount);
                        cell.Style.NumberFormat.Format = "#,##0.00";
                        break;
                    case int number:
                        cell.SetValue(number);
                        break;
                    default:
                        cell.SetValue(MemberExportService.Sanitize(Render(rows[r][c])));
                        break;
                }
            }
        }

        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(1, Math.Min(rows.Length + 1, 200));
    }

    private static IEnumerable<(string Label, string Value)> Metadata(VatExportPlan plan)
    {
        yield return ("Informe", "IVA " + plan.Report.Year + (plan.Report.Quarter is { } q ? $", {q}.º trimestre" : ", año completo"));
        yield return ("Tipo de IVA configurado", plan.Report.ConfiguredVatRate.ToString("0.##", CultureInfo.InvariantCulture) + " %");
        yield return ("Generado", plan.GeneratedAt.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture));
        yield return ("Por", plan.AdminEmail);
        yield return ("Filas", plan.Report.Rows.Count.ToString(CultureInfo.InvariantCulture));
        yield return ("NIF del pagador", plan.IncludeNif ? "Sí" : "No");
    }

    private static string Render(object? value) => value switch
    {
        null => string.Empty,
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.00", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static string KindLabel(string kind) => kind == BillingValues.KindDonation ? "Donación" : "Cuota";

    private static string SourceLabel(string source, string? method) =>
        source == BillingValues.SourceStripe ? "Stripe" : method is null ? "Manual" : $"Manual ({method})";
}
