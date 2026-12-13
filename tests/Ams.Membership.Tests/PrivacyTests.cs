using System.Text;
using System.Text.Json;
using Ams.Membership.Privacy;
using Ams.Pdf;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Membership.Tests;

public sealed class PrivacyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(5, 2021, 11, 21)]
    [InlineData(1, 2025, 11, 21)]
    [InlineData(0, 2025, 11, 21)] // never less than one year
    public void The_cutoff_goes_back_whole_years(int years, int year, int month, int day) =>
        Assert.Equal(new DateTimeOffset(year, month, day, 10, 0, 0, TimeSpan.Zero), RetentionRules.ExMemberCutoff(Now, years));

    [Fact]
    public void A_warning_counts_only_when_it_is_newer_than_the_last_activity()
    {
        Assert.True(RetentionRules.WarningStillValid(Now, Now.AddDays(-1)));
        Assert.False(RetentionRules.WarningStillValid(Now.AddDays(-40), Now.AddDays(-10)));
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    [InlineData(90, true)]
    public void The_grace_period_is_over_after_the_configured_days(int daysSince, bool over) =>
        Assert.Equal(over, RetentionRules.GraceOver(Now.AddDays(-daysSince), Now, 30));

    [Fact]
    public void Retention_defaults_follow_the_decisions_confirmed_by_the_board()
    {
        var options = new PrivacyOptions();

        Assert.True(options.Retention.ExMembers.Enabled);
        Assert.Equal(5, options.Retention.ExMembers.Years);
        Assert.True(options.Retention.ExMembers.DryRun); // irreversible: counts only until the board reviews a dry run (D-055)
        Assert.True(options.Retention.InactiveAccounts.Enabled); // confirmed 2026-12-12
        Assert.True(options.Retention.InactiveAccounts.DryRun); // irreversible: counts only until the board reviews them
        Assert.Equal(2, options.Retention.InactiveAccounts.Years);
        Assert.Equal(30, options.Retention.InactiveAccounts.GraceDays);
    }

    [Fact]
    public void The_pdf_renderer_produces_a_pdf_from_nested_json_with_accents_and_empty_lists()
    {
        using var services = new ServiceCollection().AddPdf().BuildServiceProvider();
        var json = JsonDocument.Parse("""
            {
              "about": "Datos de prueba: ñ, á, é, ü",
              "identity": { "account": { "firstName": "Ana", "birthDate": "1996-05-04", "createdAt": "2026-11-21T10:00:00+00:00" }, "roles": [] },
              "membership": { "payments": [ { "amountGross": 20.0, "payerName": null }, { "amountGross": 25.5, "payerName": "Luis" } ], "flag": true }
            }
            """).RootElement;

        var bytes = PersonalDataPdf.Render(services.GetRequiredService<IStructuredPdfRenderer>(), json);

        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        Assert.True(bytes.Length > 1000);
    }

    [Fact]
    public void The_pdf_renderer_rejects_a_document_that_is_not_an_object()
    {
        using var services = new ServiceCollection().AddPdf().BuildServiceProvider();
        var array = JsonDocument.Parse("[1,2]").RootElement;

        Assert.Throws<ArgumentException>(() => PersonalDataPdf.Render(services.GetRequiredService<IStructuredPdfRenderer>(), array));
    }
}
