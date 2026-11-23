namespace Ams.Identity.Domain;

/// <summary>
/// Age rules based on the Europe/Madrid calendar date.
/// Feb 29 choice: in non-leap years the birthday of someone born on 29 February is 1 March (so they turn 18 on
/// 1 March of the relevant non-leap year, never a day early). This is the conservative reading for legal thresholds
/// (a minor is never treated as an adult before the date every reading agrees on).
/// </summary>
internal sealed class AgeCalculator(TimeProvider timeProvider)
{
    public const int AdultAge = 18;
    public const int DigitalConsentAge = 14;

    public DateOnly Today => MadridClock.Today(timeProvider);

    public int Age(DateOnly birthDate) => AgeOn(birthDate, Today);

    public bool IsMinor(DateOnly birthDate) => Age(birthDate) < AdultAge;

    public bool IsUnder14(DateOnly birthDate) => Age(birthDate) < DigitalConsentAge;

    public static int AgeOn(DateOnly birthDate, DateOnly date)
    {
        if (date < birthDate)
        {
            throw new ArgumentOutOfRangeException(nameof(date), "Date is before the birth date.");
        }

        var age = date.Year - birthDate.Year;
        return date < BirthdayIn(birthDate, date.Year) ? age - 1 : age;
    }

    /// <summary>First date on which the person is 18.</summary>
    public static DateOnly TurnsEighteenOn(DateOnly birthDate) => BirthdayIn(birthDate, birthDate.Year + AdultAge);

    /// <summary>First date on which the person is 14.</summary>
    public static DateOnly TurnsFourteenOn(DateOnly birthDate) => BirthdayIn(birthDate, birthDate.Year + DigitalConsentAge);

    private static DateOnly BirthdayIn(DateOnly birthDate, int year) =>
        birthDate is { Month: 2, Day: 29 } && !DateTime.IsLeapYear(year)
            ? new DateOnly(year, 3, 1)
            : new DateOnly(year, birthDate.Month, birthDate.Day);
}
