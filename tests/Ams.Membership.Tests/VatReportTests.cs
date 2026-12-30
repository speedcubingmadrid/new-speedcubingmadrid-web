using Ams.Membership.Admin;
using Ams.Membership.Infrastructure;

namespace Ams.Membership.Tests;

public class VatReportTests
{
    private static Payment Paid(decimal gross, decimal? stripeRate = null, decimal stripeTax = 0m) =>
        new() { AmountGross = gross, TaxRate = stripeRate, TaxAmount = stripeTax };

    [Fact]
    public void No_rate_configured_means_no_vat()
    {
        Assert.Equal((0m, 0m), VatReportService.VatOf(Paid(10m), 0m));
    }

    [Fact]
    public void The_configured_rate_is_taken_out_of_a_tax_inclusive_price()
    {
        // 10 € with 21 % inside: base 8.26, VAT 1.74.
        Assert.Equal((21m, 1.74m), VatReportService.VatOf(Paid(10m), 21m));
    }

    [Fact]
    public void Stripe_tax_wins_over_the_configured_rate()
    {
        Assert.Equal((10m, 0.91m), VatReportService.VatOf(Paid(10m, 10m, 0.91m), 21m));
    }

    [Fact]
    public void Periods_follow_the_Madrid_calendar()
    {
        var (from, to) = VatReportService.Range(2027, 1);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero), from);
        Assert.Equal(new DateTimeOffset(2027, 3, 31, 22, 0, 0, TimeSpan.Zero), to); // summer time starts on 28 March

        var (yearFrom, yearTo) = VatReportService.Range(2027, null);
        Assert.Equal(from, yearFrom);
        Assert.Equal(new DateTimeOffset(2027, 12, 31, 23, 0, 0, TimeSpan.Zero), yearTo);
    }

    [Fact]
    public void A_full_year_has_totals_per_quarter_and_a_total()
    {
        VatReportRow Row(string type, int month, decimal gross, decimal fee) =>
            new(Guid.NewGuid(), type, new DateOnly(2027, month, 1), "membership", "stripe", null, null, null, null, gross, gross, 0m, 0m, fee, gross - fee, 0m, "eur");

        var rows = new[] { Row("charge", 2, 10m, 0.5m), Row("charge", 5, 10m, 0.5m), Row("refund", 8, -4m, 0m) };

        var totals = VatReportService.Totals(rows, null);

        Assert.Equal(["1T", "2T", "3T", "4T", "total"], totals.Select(t => t.Period));
        Assert.Equal(new VatReportTotals("3T", 0, 1, -4m, -4m, 0m, 0m, -4m), totals[2]);
        Assert.Equal(new VatReportTotals("total", 2, 1, 16m, 16m, 0m, 1m, 15m), totals[4]);
        Assert.Single(VatReportService.Totals(rows, 2));
    }
}
