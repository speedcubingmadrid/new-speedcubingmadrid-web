using Ams.Membership.Domain;

namespace Ams.Membership.Tests;

public class MailFormatTests
{
    [Fact]
    public void Dates_are_spanish_and_use_the_madrid_calendar()
    {
        // 23:30 UTC on 4 March is already 5 March in Madrid (CET, UTC+1).
        Assert.Equal("5 de marzo de 2027", MailFormat.Date(new DateTimeOffset(2027, 3, 4, 23, 30, 0, TimeSpan.Zero)));
        Assert.Equal("1 de enero de 2027", MailFormat.Date(new DateOnly(2027, 1, 1)));
        Assert.Equal("20 de noviembre de 2026", MailFormat.Date(new DateOnly(2026, 11, 20)));
    }

    [Theory]
    [InlineData(10, "10,00 €")]
    [InlineData(9.5, "9,50 €")]
    [InlineData(0.25, "0,25 €")]
    public void Euro_amounts_use_a_decimal_comma_and_the_euro_sign_after_the_number(double amount, string expected) =>
        Assert.Equal(expected, MailFormat.Amount((decimal)amount));

    [Fact]
    public void Other_currencies_show_their_code() => Assert.Equal("10,00 USD", MailFormat.Amount(10m, "usd"));
}

public class AdultPayerNoticeRuleTests
{
    private static readonly DateOnly Birth = new(2008, 11, 20);

    [Theory]
    [InlineData(2026, 11, 19, false)] // the day before the 18th birthday
    [InlineData(2026, 11, 20, true)]
    [InlineData(2026, 11, 27, true)] // last day of the window
    [InlineData(2026, 11, 28, false)]
    public void Due_from_the_18th_birthday_for_seven_days(int y, int m, int d, bool expected) =>
        Assert.Equal(expected, AdultPayerNoticeRule.IsDue(Birth, new DateOnly(y, m, d)));

    [Fact]
    public void A_29_february_birth_turns_18_on_28_february_in_a_common_year() =>
        Assert.True(AdultPayerNoticeRule.IsDue(new DateOnly(2008, 2, 29), new DateOnly(2026, 2, 28)));
}

public class BoardSummaryCountsTests
{
    [Fact]
    public void Empty_only_when_every_count_is_zero()
    {
        Assert.True(new BoardSummaryCounts(0, 0, 0, 0).IsEmpty);
        Assert.False(new BoardSummaryCounts(0, 0, 0, 1).IsEmpty);
        Assert.False(new BoardSummaryCounts(1, 0, 0, 0).IsEmpty);
    }
}
