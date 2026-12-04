using System.Globalization;

namespace Ams.Identity.Domain;

internal enum NifKind
{
    Dni,
    Nie,
}

/// <summary>
/// Spanish DNI (8 digits + control letter) and NIE (X/Y/Z + 7 digits + control letter) validation.
/// Control letter = <c>TRWAGMYFPDXBNJZSQVHLCKE[number mod 23]</c>; for NIE the leading X/Y/Z is replaced by 0/1/2.
/// </summary>
internal static class NifValidator
{
    private const string ControlLetters = "TRWAGMYFPDXBNJZSQVHLCKE";

    /// <summary>Strips whitespace and hyphens and upper-cases. Does not validate.</summary>
    public static string Clean(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        return string.Concat(input.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
    }

    public static bool IsValid(string? input) => TryNormalize(input, out _, out _);

    /// <summary>Validates and returns the normalised form (e.g. " 12345678-z " gives "12345678Z").</summary>
    public static bool TryNormalize(string? input, out string normalized, out NifKind kind)
    {
        normalized = string.Empty;
        kind = default;

        var s = Clean(input);
        if (s.Length != 9)
        {
            return false;
        }

        var isNie = s[0] is 'X' or 'Y' or 'Z';
        var digits = isNie ? s[1..8] : s[..8];
        if (!digits.All(char.IsAsciiDigit) || !char.IsAsciiLetterUpper(s[8]))
        {
            return false;
        }

        var prefix = isNie ? (s[0] - 'X').ToString(CultureInfo.InvariantCulture) : string.Empty;
        var number = int.Parse(prefix + digits, CultureInfo.InvariantCulture);
        if (ControlLetters[number % 23] != s[8])
        {
            return false;
        }

        normalized = s;
        kind = isNie ? NifKind.Nie : NifKind.Dni;
        return true;
    }
}
