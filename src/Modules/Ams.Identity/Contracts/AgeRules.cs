using Ams.Identity.Domain;
using Ams.SharedKernel.Security;

namespace Ams.Identity.Contracts;

/// <summary>Age facts at one instant (Europe/Madrid calendar date).</summary>
/// <param name="Age">Completed years.</param>
/// <param name="IsMinor">Younger than 18.</param>
/// <param name="IsUnder14">Younger than 14 (consents are given by a guardian, art. 7 LOPDGDD).</param>
public sealed record AccountAge([property: Sensitive] DateOnly BirthDate, int Age, bool IsMinor, bool IsUnder14);

/// <summary>Age rules shared by modules. Same implementation as Identity (29 February birthdays age on 1 March in non-leap years).</summary>
public static class AgeRules
{
    public static AccountAge Describe(DateOnly birthDate, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var today = MadridClock.Today(timeProvider);
        var age = AgeCalculator.AgeOn(birthDate, today < birthDate ? birthDate : today);
        return new AccountAge(birthDate, age, age < AgeCalculator.AdultAge, age < AgeCalculator.DigitalConsentAge);
    }
}

/// <summary>Validation and normalisation of account data (NIF/NIE, e-mail) for other modules.</summary>
public static class IdentityValidation
{
    /// <summary>Validates a DNI/NIE and returns its normalised form (upper case, no spaces or hyphens).</summary>
    public static bool TryNormalizeNif(string? input, out string normalized) => NifValidator.TryNormalize(input, out normalized, out _);

    /// <summary>Lower-cases and trims an e-mail address; false when it does not look like a valid address.</summary>
    public static bool TryNormalizeEmail(string? input, out string normalized)
    {
        normalized = IdentityRules.NormalizeEmail(input);
        return normalized.Length > 0 && new ContactEmailValidator().Validate(normalized).IsValid;
    }
}
