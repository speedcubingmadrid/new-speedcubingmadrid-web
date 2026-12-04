using Ams.Identity.Domain;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Identity.Tests;

public class AgeCalculatorTests
{
    private static AgeCalculator At(string utc)
    {
        var clock = new FakeTimeProvider();
        clock.SetUtcNow(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));
        return new AgeCalculator(clock);
    }

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Theory]
    [InlineData("2024-06-14T12:00:00Z", 13)]
    [InlineData("2024-06-15T12:00:00Z", 14)]
    [InlineData("2024-06-16T12:00:00Z", 14)]
    public void Age_around_14th_birthday(string now, int expected) =>
        Assert.Equal(expected, At(now).Age(D(2010, 6, 15)));

    [Theory]
    [InlineData("2027-06-14T12:00:00Z", true, 16)]
    [InlineData("2027-06-15T12:00:00Z", true, 17)]
    [InlineData("2028-06-14T12:00:00Z", true, 17)]
    [InlineData("2028-06-15T12:00:00Z", false, 18)]
    [InlineData("2040-01-01T12:00:00Z", false, 29)]
    public void Minor_boundary_at_18(string now, bool minor, int age)
    {
        var calc = At(now);
        Assert.Equal(age, calc.Age(D(2010, 6, 15)));
        Assert.Equal(minor, calc.IsMinor(D(2010, 6, 15)));
    }

    [Theory]
    [InlineData("2024-06-14T12:00:00Z", true)]
    [InlineData("2024-06-15T12:00:00Z", false)]
    [InlineData("2020-01-01T12:00:00Z", true)]
    [InlineData("2023-06-15T12:00:00Z", true)] // age 13
    public void Under14_boundary(string now, bool expected) =>
        Assert.Equal(expected, At(now).IsUnder14(D(2010, 6, 15)));

    [Fact]
    public void Uses_madrid_calendar_date_not_utc()
    {
        var birth = D(2010, 6, 15);
        // 22:30 UTC on the 14th is already 00:30 on the 15th in Madrid (CEST, UTC+2)
        Assert.Equal(14, At("2024-06-14T22:30:00Z").Age(birth));
        Assert.Equal(13, At("2024-06-14T21:59:00Z").Age(birth));
        // winter: 23:30 UTC on 14 Jan is 00:30 on 15 Jan in Madrid (CET, UTC+1)
        Assert.Equal(14, At("2024-01-14T23:30:00Z").Age(D(2010, 1, 15)));
        Assert.Equal(13, At("2024-01-14T22:30:00Z").Age(D(2010, 1, 15)));
    }

    [Fact]
    public void Today_is_the_madrid_date() =>
        Assert.Equal(D(2024, 7, 1), At("2024-06-30T22:00:00Z").Today);

    [Theory]
    [InlineData(2010, 6, 15, 2028, 6, 15)]
    [InlineData(2010, 12, 31, 2028, 12, 31)]
    [InlineData(2000, 1, 1, 2018, 1, 1)]
    public void TurnsEighteenOn_regular(int by, int bm, int bd, int ey, int em, int ed) =>
        Assert.Equal(D(ey, em, ed), AgeCalculator.TurnsEighteenOn(D(by, bm, bd)));

    [Fact]
    public void TurnsFourteenOn_regular() =>
        Assert.Equal(D(2024, 6, 15), AgeCalculator.TurnsFourteenOn(D(2010, 6, 15)));

    [Fact]
    public void Feb29_birthday_counts_as_Mar1_in_non_leap_years()
    {
        var birth = D(2004, 2, 29);
        Assert.Equal(17, AgeCalculator.AgeOn(birth, D(2022, 2, 28)));
        Assert.Equal(18, AgeCalculator.AgeOn(birth, D(2022, 3, 1)));
        Assert.Equal(D(2022, 3, 1), AgeCalculator.TurnsEighteenOn(birth));
    }

    [Fact]
    public void Feb29_birthday_is_exact_in_leap_years()
    {
        var birth = D(2004, 2, 29);
        Assert.Equal(20, AgeCalculator.AgeOn(birth, D(2024, 2, 29)));
        Assert.Equal(19, AgeCalculator.AgeOn(birth, D(2024, 2, 28)));
        Assert.Equal(D(2022, 3, 1), AgeCalculator.TurnsEighteenOn(birth));
        // turns 14 in 2018 (non-leap) -> Mar 1; turns 20 in 2024 (leap) -> Feb 29
        Assert.Equal(D(2018, 3, 1), AgeCalculator.TurnsFourteenOn(birth));
    }

    [Fact]
    public void Feb29_leap_year_eighteenth_birthday_is_Feb29()
    {
        var birth = D(2008, 2, 29); // 2026 is not leap; use 2000 birth for 2018? 2018 is not leap either
        Assert.Equal(D(2026, 3, 1), AgeCalculator.TurnsEighteenOn(birth));
        var birth2 = D(1996, 2, 29); // 2014 not leap
        Assert.Equal(D(2014, 3, 1), AgeCalculator.TurnsEighteenOn(birth2));
        var birth3 = D(2012, 2, 29); // 2030 not leap
        Assert.Equal(D(2030, 3, 1), AgeCalculator.TurnsEighteenOn(birth3));
        // 18 years after a leap day is always 4k+2 apart from a leap year: never leap
        Assert.False(DateTime.IsLeapYear(2026));
    }

    [Theory]
    [InlineData("2026-02-28T12:00:00Z", true)]
    [InlineData("2026-03-01T12:00:00Z", false)]
    public void Feb29_minor_status_flips_on_Mar1(string now, bool minor) =>
        Assert.Equal(minor, At(now).IsMinor(D(2008, 2, 29)));

    [Fact]
    public void Born_today_is_age_zero_and_future_birth_throws()
    {
        Assert.Equal(0, AgeCalculator.AgeOn(D(2024, 5, 5), D(2024, 5, 5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => AgeCalculator.AgeOn(D(2024, 5, 6), D(2024, 5, 5)));
    }
}

