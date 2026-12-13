using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Ams.Google;

/// <summary>Access tokens of the service account acting as a Workspace user (domain-wide delegation).</summary>
public interface IGoogleAccessTokenSource
{
    /// <summary>A bearer token for <paramref name="scope"/> impersonating <paramref name="subject"/>; cached until shortly before expiry.</summary>
    Task<string> GetTokenAsync(string subject, string scope, CancellationToken cancellationToken = default);
}

/// <summary>
/// OAuth 2.0 JWT bearer grant (RFC 7523) with the service account key: a self-signed RS256 assertion with <c>sub</c> = the
/// impersonated user is exchanged at the key's <c>token_uri</c>. Hand-written on purpose (no Google client library).
/// </summary>
internal sealed class ServiceAccountTokenSource(IHttpClientFactory httpClients, IOptions<GoogleOptions> options, TimeProvider time) : IGoogleAccessTokenSource, IDisposable
{
    public const string HttpClientName = "google";

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<(string Subject, string Scope), (string Token, DateTimeOffset ExpiresAt)> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ServiceAccountKey? _key;

    public async Task<string> GetTokenAsync(string subject, string scope, CancellationToken cancellationToken = default)
    {
        var cacheKey = (subject, scope);
        if (_cache.TryGetValue(cacheKey, out var cached) && time.GetUtcNow() < cached.ExpiresAt - RefreshMargin)
        {
            return cached.Token;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(cacheKey, out cached) && time.GetUtcNow() < cached.ExpiresAt - RefreshMargin)
            {
                return cached.Token;
            }

            var key = _key ??= LoadKey(options.Value.ServiceAccountKeyPath);
            var now = time.GetUtcNow();
            var assertion = CreateAssertion(key, subject, scope, now);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = assertion,
            });

            using var response = await httpClients.CreateClient(HttpClientName).PostAsync(new Uri(key.TokenUri), content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                // The body names the OAuth error (e.g. unauthorized_client = delegation missing); it never echoes the assertion.
                var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new GoogleApiException($"Google token endpoint answered {(int)response.StatusCode}: {Truncate(error)}");
            }

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(token?.AccessToken))
            {
                throw new GoogleApiException("Google token endpoint answered without access_token.");
            }

            var expiresAt = now + TimeSpan.FromSeconds(token.ExpiresIn is > 0 ? token.ExpiresIn : 3600);
            _cache[cacheKey] = (token.AccessToken, expiresAt);
            return token.AccessToken;
        }
        catch (HttpRequestException e)
        {
            throw new GoogleApiException("Google token endpoint unreachable.", e);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    internal static string CreateAssertion(ServiceAccountKey key, string subject, string scope, DateTimeOffset now)
    {
        var header = new Dictionary<string, string> { ["alg"] = "RS256", ["typ"] = "JWT" };
        if (!string.IsNullOrEmpty(key.PrivateKeyId))
        {
            header["kid"] = key.PrivateKeyId;
        }

        var issuedAt = now.ToUnixTimeSeconds();
        var payload = new Dictionary<string, object>
        {
            ["iss"] = key.ClientEmail,
            ["sub"] = subject,
            ["scope"] = scope,
            ["aud"] = key.TokenUri,
            ["iat"] = issuedAt,
            ["exp"] = issuedAt + (long)Lifetime.TotalSeconds,
        };

        var unsigned = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(key.PrivateKey);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return unsigned + "." + Base64Url(signature);
    }

    internal static ServiceAccountKey LoadKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new GoogleApiException("Google service account key file not found (Google:ServiceAccountKeyPath).");
        }

        ServiceAccountKey? key;
        try
        {
            key = JsonSerializer.Deserialize<ServiceAccountKey>(File.ReadAllText(path));
        }
        catch (JsonException e)
        {
            throw new GoogleApiException("Google service account key file is not valid JSON.", e);
        }

        if (key is null || key.Type != "service_account" || string.IsNullOrEmpty(key.ClientEmail) || string.IsNullOrEmpty(key.PrivateKey)
            || !Uri.TryCreate(key.TokenUri, UriKind.Absolute, out var tokenUri) || tokenUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new GoogleApiException("Google service account key file is incomplete (type, client_email, private_key, https token_uri).");
        }

        return key;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Truncate(string value) => value.Length <= 300 ? value : value[..300];

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }
}

/// <summary>The fields of the downloaded service account JSON key that the token grant needs.</summary>
internal sealed class ServiceAccountKey
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("client_email")]
    public string ClientEmail { get; set; } = string.Empty;

    [JsonPropertyName("private_key_id")]
    public string? PrivateKeyId { get; set; }

    [JsonPropertyName("private_key")]
    public string PrivateKey { get; set; } = string.Empty;

    [JsonPropertyName("token_uri")]
    public string TokenUri { get; set; } = "https://oauth2.googleapis.com/token";
}
