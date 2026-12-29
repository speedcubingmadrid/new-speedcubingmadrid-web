using Ams.Identity.Guardians;

namespace Ams.Identity.Tests;

/// <summary>The 18th-birthday notice window of <see cref="GuardianshipService.TurnedAdultWithin"/> (7 days, today included).</summary>
public class GuardianAdultWindowTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);

    [Theory]
    [InlineData("2008-12-29", true)] // the birthday is today
    [InlineData("2008-12-23", true)] // six days ago
    [InlineData("2008-12-22", false)] // seven days ago: already told on the first day of the window
    [InlineData("2008-12-30", false)] // still 17
    [InlineData("1990-01-01", false)] // long an adult
    [InlineData("2020-06-01", false)] // a child
    [InlineData("2026-12-27", false)] // born two days ago (the window starts before the birth date)
    public void Detects_an_18th_birthday_in_the_last_days(string birthDate, bool expected) =>
        Assert.Equal(expected, GuardianshipService.TurnedAdultWithin(DateOnly.Parse(birthDate, System.Globalization.CultureInfo.InvariantCulture), Today));

    [Fact]
    public void A_29_february_birthday_turns_18_on_1_march_of_a_non_leap_year() =>
        Assert.True(GuardianshipService.TurnedAdultWithin(new DateOnly(2008, 2, 29), new DateOnly(2026, 3, 1)));
}
