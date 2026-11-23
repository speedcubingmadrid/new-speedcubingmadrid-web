using System.Globalization;
using System.Text;

namespace Ams.Identity.Domain;

/// <summary>
/// Generates <c>firstname.lastname</c> usernames: first token of the first name + "." + first token of the last name,
/// diacritics removed, lower-case, only <c>[a-z0-9._]</c>, 3 to 30 characters, numeric suffix (2, 3, ...) on collision.
/// Pure: the "is taken" check is injected.
/// </summary>
internal static class UsernameGenerator
{
    public const int MinLength = 3;
    public const int MaxLength = 30;
    public const string Fallback = "user";
    private const int MaxAttempts = 10_000;

    private static readonly char[] Separators = [' ', '\t', '-', '‐', '‑', '_', '.'];

    /// <summary>Builds the base username (no collision handling).</summary>
    public static string BuildBase(string? firstName, string? lastName)
    {
        var first = FirstToken(firstName);
        var last = FirstToken(lastName);

        var joined = (first.Length, last.Length) switch
        {
            (0, 0) => Fallback,
            (0, _) => last,
            (_, 0) => first,
            _ => first + "." + last,
        };

        if (joined.Length > MaxLength)
        {
            joined = joined[..MaxLength].TrimEnd('.');
        }

        while (joined.Length < MinLength)
        {
            joined += "0";
        }

        return joined;
    }

    /// <summary>Returns the first free username, trying the base and then base2, base3, ...</summary>
    public static async Task<string> GenerateAsync(
        string? firstName,
        string? lastName,
        Func<string, CancellationToken, Task<bool>> isTaken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(isTaken);
        var baseName = BuildBase(firstName, lastName);

        if (!await isTaken(baseName, cancellationToken))
        {
            return baseName;
        }

        for (var n = 2; n <= MaxAttempts; n++)
        {
            var suffix = n.ToString(CultureInfo.InvariantCulture);
            var stem = baseName.Length + suffix.Length > MaxLength
                ? baseName[..(MaxLength - suffix.Length)].TrimEnd('.')
                : baseName;
            var candidate = stem + suffix;
            if (!await isTaken(candidate, cancellationToken))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Could not find a free username.");
    }

    /// <summary>
    /// First whitespace- or hyphen-separated token that still has content after normalisation, reduced to
    /// <c>[a-z0-9]</c>. "García-López" gives "garcia", "O'Brien" gives "obrien", "Ñandú" gives "nandu".
    /// </summary>
    private static string FirstToken(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        foreach (var raw in name.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = Sanitize(raw);
            if (token.Length > 0)
            {
                return token;
            }
        }

        return string.Empty;
    }

    private static string Sanitize(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(ch);
            if (lower is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                sb.Append(lower);
            }
        }

        return sb.ToString();
    }
}
