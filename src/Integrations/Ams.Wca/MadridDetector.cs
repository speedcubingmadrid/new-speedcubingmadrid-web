using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;

namespace Ams.Wca;

/// <summary>
/// Decides whether a WCA city string refers to Madrid (Q-010). Case and diacritic insensitive, whole-word
/// match: "Alcalá de Henares, Madrid" matches, "Madridejos, Toledo" does not.
/// </summary>
public sealed class MadridDetector
{
    private readonly string[] _keywords;

    public MadridDetector(IOptions<WcaOptions> options)
        : this(options.Value.MadridKeywords)
    {
    }

    // Internal so the DI container sees a single public constructor (tests use it via InternalsVisibleTo).
    internal MadridDetector(IEnumerable<string>? keywords = null)
    {
        var list = (keywords ?? [])
            .Select(Normalize)
            .Where(k => k.Length > 0)
            .Select(k => $" {k} ")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        _keywords = list.Length > 0 ? list : [" madrid "];
    }

    public bool IsMadrid(string? city)
    {
        if (string.IsNullOrWhiteSpace(city))
        {
            return false;
        }

        var haystack = $" {Normalize(city)} ";
        return _keywords.Any(k => haystack.Contains(k, StringComparison.Ordinal));
    }

    public bool IsMadrid(WcaCompetition competition) => IsMadrid(competition.City);

    internal static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastSpace = true;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastSpace = false;
            }
            else if (!lastSpace)
            {
                sb.Append(' ');
                lastSpace = true;
            }
        }

        return sb.ToString().TrimEnd();
    }
}
