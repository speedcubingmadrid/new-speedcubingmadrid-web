using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Ams.Wca;

/// <summary>Section <c>Wca:OAuth</c>: the WCA OAuth application (sign in with the WCA). Off while <see cref="ClientId"/> is empty.</summary>
public sealed class WcaOAuthOptions
{
    public const string SectionName = "Wca:OAuth";

    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    public string AuthorizeUrl { get; set; } = "https://www.worldcubeassociation.org/oauth/authorize";

    public string TokenUrl { get; set; } = "https://www.worldcubeassociation.org/oauth/token";

    /// <summary><c>/me</c> of the API (Bearer token).</summary>
    public string MeUrl { get; set; } = "https://www.worldcubeassociation.org/api/v0/me";

    /// <summary>
    /// Local development only: the WCA pages are replaced by the simulator under <c>/api/dev/wca</c> and the token exchange by
    /// <see cref="Testing.FakeWcaOAuthClient"/>. Refused at start-up in Production.
    /// </summary>
    public bool Simulator { get; set; }

    public bool Enabled => Simulator || !string.IsNullOrWhiteSpace(ClientId);
}

/// <summary>The person behind a WCA sign-in (<c>/api/v0/me</c>, scope <c>public</c>). <see cref="WcaId"/> is null until the first competition.</summary>
public sealed record WcaPerson(int UserId, string? WcaId, string Name, string? CountryIso2);

/// <summary>PKCE pair (RFC 7636, S256).</summary>
public sealed record WcaPkce(string Verifier, string Challenge)
{
    public static WcaPkce Create()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return new WcaPkce(verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Thrown when the WCA does not answer the code exchange or <c>/me</c> as expected. The message never carries tokens.</summary>
public sealed class WcaOAuthException(string message, Exception? inner = null) : Exception(message, inner);

public interface IWcaOAuthClient
{
    /// <summary>The URL to send the browser to (scope <c>public</c>).</summary>
    string BuildAuthorizeUrl(string redirectUri, string state, string codeChallenge);

    /// <summary>Exchanges the authorization code and reads <c>/me</c>. The access token is used once and never kept.</summary>
    Task<WcaPerson> GetPersonAsync(string code, string redirectUri, string codeVerifier, CancellationToken cancellationToken);
}

internal sealed class WcaOAuthClient(HttpClient http, IOptions<WcaOAuthOptions> options) : IWcaOAuthClient
{
    public string BuildAuthorizeUrl(string redirectUri, string state, string codeChallenge)
    {
        var o = options.Value;
        var query = string.Join('&',
            "response_type=code",
            "client_id=" + Uri.EscapeDataString(o.ClientId),
            "redirect_uri=" + Uri.EscapeDataString(redirectUri),
            "scope=public",
            "state=" + Uri.EscapeDataString(state),
            "code_challenge=" + Uri.EscapeDataString(codeChallenge),
            "code_challenge_method=S256");
        return o.AuthorizeUrl + (o.AuthorizeUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;
    }

    public async Task<WcaPerson> GetPersonAsync(string code, string redirectUri, string codeVerifier, CancellationToken cancellationToken)
    {
        var o = options.Value;
        string token;
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["client_id"] = o.ClientId,
                ["client_secret"] = o.ClientSecret,
                ["redirect_uri"] = redirectUri, // the WCA requires it on the exchange too
                ["code_verifier"] = codeVerifier,
            });
            using var response = await http.PostAsync(o.TokenUrl, form, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new WcaOAuthException($"WCA token endpoint answered {(int)response.StatusCode}.");
            }

            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
            token = doc.RootElement.TryGetProperty("access_token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : throw new WcaOAuthException("WCA token response has no access_token.");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new WcaOAuthException("WCA token exchange failed.", e);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, o.MeUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new WcaOAuthException($"WCA /me answered {(int)response.StatusCode}.");
            }

            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
            return WcaJson.ParsePerson(doc.RootElement.TryGetProperty("me", out var me) ? me : throw new WcaOAuthException("WCA /me has no 'me' object."));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new WcaOAuthException("WCA /me failed.", e);
        }
    }
}

/// <summary>WCA ID format helpers for other projects.</summary>
public static class WcaIds
{
    /// <summary>The WCA ID in canonical form (<c>2015GARC01</c>), or null when <paramref name="value"/> is not one.</summary>
    public static string? Normalize(string? value) => WcaJson.NormalizeWcaId(value);
}
