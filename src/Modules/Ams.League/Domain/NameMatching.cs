using System.Globalization;
using System.Text;

namespace Ams.League.Domain;

/// <summary>
/// "¿Eres tú?" (functional spec, members without a WCA ID): whether a new WCA ID's public name looks like a member's name. Only
/// a hint for an e-mail that asks the person to link it themselves; nothing is ever linked by the name alone.
/// </summary>
internal static class NameMatching
{
    // Particles of Spanish (and a few other) surnames: "García de la Fuente" and "García Fuente" match.
    private static readonly HashSet<string> Particles = new(StringComparer.Ordinal) { "de", "del", "la", "las", "los", "y", "i", "da", "do", "dos", "van", "von" };

    /// <summary>
    /// True when both names have the same words (ignoring case, accents, punctuation, surname particles and a part in brackets,
    /// which the WCA uses for a name in another script), or when the shorter one has at least two words, starts with the same
    /// first name and all its words are in the longer one ("Ana García" and "Ana García López").
    /// </summary>
    public static bool Matches(string firstName, string lastName, string wcaName)
    {
        var member = Words($"{firstName} {lastName}");
        var wca = Words(wcaName);
        if (member.Count == 0 || wca.Count == 0)
        {
            return false;
        }

        if (member.ToHashSet(StringComparer.Ordinal).SetEquals(wca))
        {
            return true;
        }

        var (shorter, longer) = member.Count <= wca.Count ? (member, wca) : (wca, member);
        return shorter.Count >= 2
            && string.Equals(shorter[0], longer[0], StringComparison.Ordinal)
            && shorter.All(w => longer.Contains(w, StringComparer.Ordinal));
    }

    internal static List<string> Words(string name)
    {
        var withoutBrackets = new StringBuilder();
        var depth = 0;
        foreach (var c in name ?? string.Empty)
        {
            depth += c == '(' ? 1 : c == ')' && depth > 0 ? -1 : 0;
            if (depth == 0 && c != ')')
            {
                withoutBrackets.Append(c);
            }
        }

        var plain = new StringBuilder();
        foreach (var c in withoutBrackets.ToString().Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            plain.Append(char.IsLetter(c) ? char.ToLowerInvariant(c) : ' ');
        }

        return plain.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !Particles.Contains(w))
            .ToList();
    }
}
