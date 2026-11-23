using System.Reflection;
using Ams.Membership.Domain;

namespace Ams.Membership.Application;

/// <summary>
/// Versioned consent texts embedded in the assembly (<c>Consents/texts/es/{type}.{version}.md</c>, Markdown).
/// Old versions stay in the repo so the text a person accepted can always be shown again.
/// </summary>
internal static class ConsentTexts
{
    public const string Language = "es";

    /// <summary>Markdown of the current version of <paramref name="type"/>.</summary>
    public static string Current(string type) => Get(type, ConsentTypes.CurrentVersion);

    public static string Get(string type, string version)
    {
        var name = $"consents/{Language}/{type}.{version}.md";
        using var stream = typeof(ConsentTexts).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Consent text resource '{name}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
}
