using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Ams.SharedKernel.Security;

/// <summary>Section <c>Altcha</c>.</summary>
public sealed class AltchaOptions
{
    public const string SectionName = "Altcha";

    /// <summary>False makes <see cref="IAltchaService.Verify"/> accept everything (tests, offline development).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>HMAC-SHA256 key. Empty = random per process (fine for one instance; set it in staging/production).</summary>
    public string? HmacKey { get; set; }

    /// <summary>Upper bound of the secret number the browser brute-forces (difficulty).</summary>
    public int MaxNumber { get; set; } = 100_000;

    public TimeSpan Expiry { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Challenge JSON consumed by the ALTCHA widget (v1 format; note the lower-case <c>maxnumber</c>).</summary>
public sealed record AltchaChallenge(
    [property: JsonPropertyName("algorithm")] string Algorithm,
    [property: JsonPropertyName("challenge")] string Challenge,
    [property: JsonPropertyName("maxnumber")] int MaxNumber,
    [property: JsonPropertyName("salt")] string Salt,
    [property: JsonPropertyName("signature")] string Signature);

/// <summary>Server side of ALTCHA (proof-of-work captcha). Shared by registration, join and contact forms.</summary>
public interface IAltchaService
{
    bool Enabled { get; }

    AltchaChallenge CreateChallenge();

    /// <summary>Verifies the base64 JSON payload posted by the widget. Each solution is accepted once.</summary>
    bool Verify(string? payload);
}

/// <summary>
/// ALTCHA v1: <c>challenge = SHA-256(salt + number)</c>, <c>signature = HMAC-SHA256(key, challenge)</c>, hex encoded; the
/// salt carries <c>?expires=&lt;unix seconds&gt;</c>. Replay protection keeps accepted signatures in memory until they
/// expire (single instance deployment).
/// </summary>
public sealed class AltchaService : IAltchaService
{
    private const string Algorithm = "SHA-256";
    private readonly AltchaOptions _options;
    private readonly TimeProvider _time;
    private readonly byte[] _key;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _used = new();

    public AltchaService(IOptions<AltchaOptions> options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options.Value;
        _time = time;
        _key = string.IsNullOrEmpty(_options.HmacKey) ? RandomNumberGenerator.GetBytes(32) : Encoding.UTF8.GetBytes(_options.HmacKey);
    }

    public bool Enabled => _options.Enabled;

    public AltchaChallenge CreateChallenge()
    {
        var expires = _time.GetUtcNow().Add(_options.Expiry).ToUnixTimeSeconds();
        var salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)) + "?expires=" + expires.ToString(CultureInfo.InvariantCulture);
        var number = RandomNumberGenerator.GetInt32(_options.MaxNumber + 1);
        var challenge = Sha256Hex(salt + number.ToString(CultureInfo.InvariantCulture));
        return new AltchaChallenge(Algorithm, challenge, _options.MaxNumber, salt, Sign(challenge));
    }

    public bool Verify(string? payload)
    {
        if (!_options.Enabled)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 2000)
        {
            return false;
        }

        string challenge, salt, signature;
        int number;
        try
        {
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            var root = doc.RootElement;
            if (root.GetProperty("algorithm").GetString() != Algorithm)
            {
                return false;
            }

            challenge = root.GetProperty("challenge").GetString() ?? string.Empty;
            salt = root.GetProperty("salt").GetString() ?? string.Empty;
            signature = root.GetProperty("signature").GetString() ?? string.Empty;
            number = root.GetProperty("number").GetInt32();
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }

        var now = _time.GetUtcNow();
        if (number < 0 || number > _options.MaxNumber || !TryGetExpiry(salt, out var expires) || expires <= now)
        {
            return false;
        }

        if (!FixedEquals(Sign(challenge), signature) || !FixedEquals(Sha256Hex(salt + number.ToString(CultureInfo.InvariantCulture)), challenge))
        {
            return false;
        }

        // Single use: the first verification of a signature wins.
        if (_used.Count > 256)
        {
            foreach (var (key, until) in _used)
            {
                if (until <= now)
                {
                    _used.TryRemove(key, out _);
                }
            }
        }

        return _used.TryAdd(signature, expires);
    }

    private static bool TryGetExpiry(string salt, out DateTimeOffset expires)
    {
        expires = default;
        const string marker = "?expires=";
        var index = salt.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            return false;
        }

        var value = salt.AsSpan(index + marker.Length);
        var end = value.IndexOf('&');
        if (end >= 0)
        {
            value = value[..end];
        }

        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        expires = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return true;
    }

    private string Sign(string challenge) => Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(challenge)));

    private static string Sha256Hex(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}

public static class AltchaServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IAltchaService"/> (singleton) once; safe to call from several modules.</summary>
    public static IServiceCollection AddAltcha(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<IAltchaService, AltchaService>();
        services.Configure<AltchaOptions>(configuration.GetSection(AltchaOptions.SectionName));
        return services;
    }
}
