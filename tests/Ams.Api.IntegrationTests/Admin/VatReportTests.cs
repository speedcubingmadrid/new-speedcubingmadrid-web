using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>
/// VAT report (<c>GET /api/admin/reports/vat</c>, <c>POST /api/admin/reports/vat/export</c>). The database is shared by the
/// suite, so each test seeds its payments in a far-future year of its own.
/// </summary>
[Collection(ApiTestGroup.Name)]
public class VatReportTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private static int lastYear = 2060;

    /// <summary>Two years apart: each seed also writes a payment on 1 January of the next year.</summary>
    private static int UniqueYear() => Interlocked.Add(ref lastYear, 2);

    private static DateTimeOffset Madrid(int year, int month, int day, int hour = 12) =>
        new DateTimeOffset(year, month, day, hour, 0, 0, month is >= 4 and <= 10 ? TimeSpan.FromHours(2) : TimeSpan.FromHours(1)).ToUniversalTime();

    private async Task<ApiClient> BoardAsync()
    {
        var admin = Host.NewClient();
        await AdminTestAuth.SignInAsync(admin);
        return admin;
    }

    private async Task<(Guid Member, Guid Stripe, Guid Manual)> SeedAsync(int year)
    {
        var member = Guid.NewGuid();
        var stripe = Guid.CreateVersion7();
        var manual = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        db.Members.Add(new Member { AccountId = member, Nif = "12345678Z", CreatedAt = now, UpdatedAt = now });
        Payment Add(Guid id, DateTimeOffset paidAt, Action<Payment> set)
        {
            var p = new Payment { Id = id, AccountId = member, StripeInvoiceId = "in_vat_" + id.ToString("N"), AmountGross = 10m, AmountNet = 10m, PaidAt = paidAt, CreatedAt = now, UpdatedAt = now };
            set(p);
            db.Payments.Add(p);
            return p;
        }

        Add(stripe, Madrid(year, 2, 10), p =>
        {
            p.Source = "stripe";
            p.StripeFee = 0.5m;
            p.AmountNet = 9.5m;
            p.ReceiptNumber = "1234-5678";
            p.PayerName = "Ana Pagadora";
        });
        Add(manual, Madrid(year, 5, 5), p =>
        {
            p.Source = "manual";
            p.Method = "bizum";
            p.RefundedAmount = 4m;
            p.RefundedAt = Madrid(year, 8, 1);
            p.Status = "partially_refunded";
        });
        Add(Guid.CreateVersion7(), Madrid(year, 3, 1), p => p.Status = "failed");
        // Stripe Tax: 21 % inside 10 €. 23:30 on 31 December in Madrid is still this year; 00:30 on 1 January is not.
        Add(Guid.CreateVersion7(), Madrid(year, 12, 31, 23).AddMinutes(30), p =>
        {
            p.TaxRate = 21m;
            p.TaxAmount = 1.74m;
        });
        Add(Guid.CreateVersion7(), Madrid(year + 1, 1, 1, 0).AddMinutes(30), _ => { });
        await db.SaveChangesAsync();
        return (member, stripe, manual);
    }

    private static decimal Dec(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

    [Fact]
    public async Task The_year_lists_charges_and_refunds_with_totals_per_quarter()
    {
        var year = UniqueYear();
        var (_, stripe, manual) = await SeedAsync(year);
        using var admin = await BoardAsync();

        var response = await admin.GetAsync($"/api/admin/reports/vat?year={year}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await ApiClient.JsonAsync(response);
        Assert.Equal(0m, Dec(report, "configuredVatRate"));

        var rows = report.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["charge", "charge", "refund", "charge"], rows.Select(r => r.GetProperty("type").GetString()));
        Assert.Equal(stripe, rows[0].GetProperty("paymentId").GetGuid());
        Assert.Equal("Ana Pagadora", rows[0].GetProperty("payerName").GetString());
        Assert.Equal(9.5m, Dec(rows[0], "net"));
        Assert.Equal(manual, rows[2].GetProperty("paymentId").GetGuid());
        Assert.Equal(-4m, Dec(rows[2], "gross"));
        Assert.Equal($"{year}-08-01", rows[2].GetProperty("date").GetString());
        Assert.Equal(8.26m, Dec(rows[3], "base"));
        Assert.Equal(1.74m, Dec(rows[3], "vat"));
        Assert.False(rows[0].TryGetProperty("payerNif", out _));

        var totals = report.GetProperty("totals").EnumerateArray().ToList();
        Assert.Equal(5, totals.Count);
        Assert.Equal(-4m, Dec(totals[2], "gross"));
        Assert.Equal(1.74m, Dec(totals[3], "vat"));
        Assert.Equal(26m, Dec(totals[4], "gross"));
        Assert.Equal(0.5m, Dec(totals[4], "stripeFee"));

        var q3 = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/reports/vat?year={year}&quarter=3"));
        Assert.Equal("refund", Assert.Single(q3.GetProperty("rows").EnumerateArray()).GetProperty("type").GetString());
        Assert.Single(q3.GetProperty("totals").EnumerateArray());
    }

    [Fact]
    public async Task The_export_holds_the_payer_nif_only_with_a_reason()
    {
        var year = UniqueYear();
        await SeedAsync(year);
        using var admin = await BoardAsync();

        var plain = await admin.PostAsync("/api/admin/reports/vat/export", new { year, quarter = 1, format = "csv" });
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        var csv = await plain.Content.ReadAsStringAsync();
        Assert.Contains("Ana Pagadora", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("NIF pagador", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("12345678Z", csv, StringComparison.Ordinal);
        Assert.Equal($"informe-iva-{year}-1T.csv", plain.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        var noReason = await admin.PostAsync("/api/admin/reports/vat/export", new { year, format = "csv", includeNif = true });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Contains("reason_required", await noReason.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var withNif = await admin.PostAsync("/api/admin/reports/vat/export", new { year, format = "csv", includeNif = true, reason = "Declaración trimestral" });
        Assert.Equal(HttpStatusCode.OK, withNif.StatusCode);
        Assert.Contains("12345678Z", await withNif.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var xlsx = await admin.PostAsync("/api/admin/reports/vat/export", new { year, format = "xlsx" });
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Invalid_periods_are_rejected_and_the_report_is_board_only()
    {
        using var admin = await BoardAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/reports/vat?year=1999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/reports/vat?year=2027&quarter=5")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/admin/reports/vat/export", new { year = 2027, format = "pdf" })).StatusCode);

        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/reports/vat?year=2027")).StatusCode);
    }
}
