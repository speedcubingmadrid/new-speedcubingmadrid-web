using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Ams.Wca.Testing;

/// <summary>
/// In-memory <see cref="IWcaOAuthClient"/> for tests and the local simulator: the authorize URL points at the simulator page
/// (<see cref="SimulatorAuthorizePath"/>), <see cref="IssueCode"/> plays the WCA's consent screen and the exchange returns the
/// person of that code once, checking the PKCE verifier like a strict server would.
/// </summary>
public sealed class FakeWcaOAuthClient : IWcaOAuthClient
{
    public const string SimulatorAuthorizePath = "/api/dev/wca/authorize";

    private readonly ConcurrentDictionary<string, (WcaPerson Person, string Challenge, string RedirectUri)> _codes = new(StringComparer.Ordinal);

    /// <summary>When set, the exchange throws it (simulates the WCA being down or refusing the code).</summary>
    public Exception? FailWith { get; set; }

    public string BuildAuthorizeUrl(string redirectUri, string state, string codeChallenge) =>
        SimulatorAuthorizePath
        + "?redirect_uri=" + Uri.EscapeDataString(redirectUri)
        + "&state=" + Uri.EscapeDataString(state)
        + "&code_challenge=" + Uri.EscapeDataString(codeChallenge);

    /// <summary>A one-time code for <paramref name="person"/>, bound to the challenge and redirect URI of the request.</summary>
    public string IssueCode(WcaPerson person, string codeChallenge, string redirectUri)
    {
        ArgumentNullException.ThrowIfNull(person);
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _codes[code] = (person, codeChallenge, redirectUri);
        return code;
    }

    public Task<WcaPerson> GetPersonAsync(string code, string redirectUri, string codeVerifier, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailWith is not null)
        {
            throw FailWith;
        }

        if (!_codes.TryRemove(code ?? string.Empty, out var entry) || entry.RedirectUri != redirectUri || entry.Challenge != Challenge(codeVerifier))
        {
            throw new WcaOAuthException("Unknown, reused or mismatched authorization code.");
        }

        return Task.FromResult(entry.Person);
    }

    private static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier ?? string.Empty))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
