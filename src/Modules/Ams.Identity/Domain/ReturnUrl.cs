namespace Ams.Identity.Domain;

/// <summary>
/// <c>returnUrl</c> validation against open redirects: only same-site relative paths are accepted. The web applies the
/// same rule on its side (documented in docs/technical/identity.md).
/// </summary>
internal static class ReturnUrl
{
    public const string Default = "/";
    public const int MaxLength = 500;

    public static bool IsSafe(string? url)
    {
        if (string.IsNullOrEmpty(url) || url.Length > MaxLength || url[0] != '/')
        {
            return false;
        }

        // "//host" and "/\host" are treated as protocol-relative by browsers; backslashes and control characters are never valid.
        if (url.Length > 1 && (url[1] == '/' || url[1] == '\\'))
        {
            return false;
        }

        foreach (var c in url)
        {
            if (c == '\\' || char.IsControl(c))
            {
                return false;
            }
        }

        return Uri.TryCreate(url, UriKind.Relative, out _);
    }

    /// <summary>The URL when safe, otherwise <see cref="Default"/>.</summary>
    public static string Sanitize(string? url) => IsSafe(url) ? url! : Default;
}
