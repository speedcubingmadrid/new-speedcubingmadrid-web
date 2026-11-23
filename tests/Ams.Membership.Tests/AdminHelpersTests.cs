using Ams.Membership.Admin;
using Ams.Membership.Infrastructure;

namespace Ams.Membership.Tests;

public sealed class AdminHelpersTests
{
    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+34600", "'+34600")]
    [InlineData("-x", "'-x")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("Ana", "Ana")]
    [InlineData("", "")]
    public void Spreadsheet_formula_prefixes_are_neutralised(string input, string expected) =>
        Assert.Equal(expected, MemberExportService.Sanitize(input));

    [Theory]
    [InlineData("  María-José ÁLVAREZ ", "maria-jose alvarez")]
    [InlineData("Ñandú", "nandu")]
    public void Search_text_is_folded(string input, string expected) =>
        Assert.Equal(expected, MemberDirectory.Fold(input));

    [Fact]
    public void Origin_is_stripe_with_a_subscription_otherwise_it_follows_the_periods()
    {
        Assert.Equal("stripe", MemberDirectory.OriginOf(true, [BillingValues.CauseManual]));
        Assert.Equal("manual", MemberDirectory.OriginOf(false, [BillingValues.CauseManual, BillingValues.CauseRenewal]));
        Assert.Equal("migrated", MemberDirectory.OriginOf(false, [BillingValues.CauseMigrated]));
        Assert.Equal("stripe", MemberDirectory.OriginOf(false, [BillingValues.CauseJoin]));
    }
}
