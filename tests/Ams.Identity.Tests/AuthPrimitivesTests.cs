using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ams.Identity.Domain;
using Ams.SharedKernel.Security;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Identity.Tests;

public class TokenHasherTests
{
    [Fact]
    public void Generate_returns_url_safe_unique_tokens_of_32_bytes()
    {
        var a = TokenHasher.Generate();
        var b = TokenHasher.Generate();

        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
    }

    [Fact]
    public void Hash_is_lower_case_hex_sha256_and_deterministic()
    {
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", TokenHasher.Hash("hello"));
        Assert.Equal(TokenHasher.Hash("x"), TokenHasher.Hash("x"));
        Assert.NotEqual(TokenHasher.Hash("x"), TokenHasher.Hash("y"));
    }

    [Fact]
    public void Hash_never_contains_the_token()
    {
        var token = TokenHasher.Generate();
        Assert.DoesNotContain(token, TokenHasher.Hash(token), StringComparison.Ordinal);
        Assert.Equal(64, TokenHasher.Hash(token).Length);
    }
}

public class ReturnUrlTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/cuenta")]
    [InlineData("/unete?paso=2&x=1#datos")]
    [InlineData("/competiciones/madrid-open-2026")]
    public void Accepts_same_site_relative_paths(string url) => Assert.True(ReturnUrl.IsSafe(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("cuenta")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost/cuenta")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/ok\r\nSet-Cookie: x=1")]
    [InlineData("/a\\b")]
    public void Rejects_everything_else(string? url) => Assert.False(ReturnUrl.IsSafe(url));

    [Fact]
    public void Rejects_overlong_urls() => Assert.False(ReturnUrl.IsSafe("/" + new string('a', ReturnUrl.MaxLength)));

    [Fact]
    public void Sanitize_falls_back_to_the_home_page()
    {
        Assert.Equal("/cuenta", ReturnUrl.Sanitize("/cuenta"));
        Assert.Equal("/", ReturnUrl.Sanitize("//evil.example"));
        Assert.Equal("/", ReturnUrl.Sanitize(null));
    }
}

public class LoginFailureTrackerTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 17, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Requires_altcha_from_the_third_failure()
    {
        var tracker = new LoginFailureTracker(_time);
        var key = LoginFailureTracker.Key("1.2.3.4", "a@b.es");

        Assert.False(tracker.RequiresAltcha(key));
        tracker.RecordFailure(key);
        tracker.RecordFailure(key);
        Assert.False(tracker.RequiresAltcha(key));
        Assert.Equal(3, tracker.RecordFailure(key));
        Assert.True(tracker.RequiresAltcha(key));
    }

    [Fact]
    public void Keys_are_independent_per_ip_and_email_and_reset_clears()
    {
        var tracker = new LoginFailureTracker(_time);
        var key = LoginFailureTracker.Key("1.2.3.4", "a@b.es");
        for (var i = 0; i < 3; i++)
        {
            tracker.RecordFailure(key);
        }

        Assert.Equal(0, tracker.Count(LoginFailureTracker.Key("5.6.7.8", "a@b.es")));
        Assert.Equal(0, tracker.Count(LoginFailureTracker.Key("1.2.3.4", "c@d.es")));
        tracker.Reset(key);
        Assert.False(tracker.RequiresAltcha(key));
    }

    [Fact]
    public void Failures_expire_after_the_window()
    {
        var tracker = new LoginFailureTracker(_time);
        var key = LoginFailureTracker.Key(null, "a@b.es");
        for (var i = 0; i < 3; i++)
        {
            tracker.RecordFailure(key);
        }

        _time.Advance(LoginFailureTracker.Window + TimeSpan.FromSeconds(1));

        Assert.Equal(0, tracker.Count(key));
        Assert.Equal(1, tracker.RecordFailure(key));
    }
}

public class AltchaServiceTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 17, 10, 0, 0, TimeSpan.Zero));

    private AltchaService Create(bool enabled = true, string? key = "unit-test-key", int maxNumber = 2000) =>
        new(Options.Create(new AltchaOptions { Enabled = enabled, HmacKey = key, MaxNumber = maxNumber }), _time);

    /// <summary>Plays the widget: finds the secret number and builds the base64 JSON payload.</summary>
    internal static string Solve(AltchaChallenge challenge, Func<AltchaChallenge, AltchaChallenge>? tamper = null)
    {
        for (var number = 0; number <= challenge.MaxNumber; number++)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(challenge.Salt + number)));
            if (hash == challenge.Challenge)
            {
                var c = tamper?.Invoke(challenge) ?? challenge;
                var json = JsonSerializer.Serialize(new { algorithm = c.Algorithm, challenge = c.Challenge, number, salt = c.Salt, signature = c.Signature });
                return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
            }
        }

        throw new InvalidOperationException("No solution found");
    }

    [Fact]
    public void A_solved_challenge_verifies()
    {
        var altcha = Create();
        Assert.True(altcha.Verify(Solve(altcha.CreateChallenge())));
    }

    [Fact]
    public void Challenge_uses_the_v1_wire_format()
    {
        var challenge = Create().CreateChallenge();
        var json = JsonSerializer.Serialize(challenge);

        Assert.Contains("\"maxnumber\":2000", json, StringComparison.Ordinal);
        Assert.Equal("SHA-256", challenge.Algorithm);
        Assert.Contains("?expires=", challenge.Salt, StringComparison.Ordinal);
    }

    [Fact]
    public void An_expired_solution_is_rejected()
    {
        var altcha = Create();
        var payload = Solve(altcha.CreateChallenge());

        _time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        Assert.False(altcha.Verify(payload));
    }

    [Fact]
    public void A_replayed_solution_is_rejected()
    {
        var altcha = Create();
        var payload = Solve(altcha.CreateChallenge());

        Assert.True(altcha.Verify(payload));
        Assert.False(altcha.Verify(payload));
    }

    [Fact]
    public void A_tampered_signature_is_rejected()
    {
        var altcha = Create();
        var payload = Solve(altcha.CreateChallenge(), c => c with { Signature = new string('0', 64) });

        Assert.False(altcha.Verify(payload));
    }

    [Fact]
    public void A_tampered_expiry_is_rejected()
    {
        var altcha = Create();
        var challenge = altcha.CreateChallenge();
        // Extending the expiry changes the salt, so the challenge hash and the signature no longer match.
        var payload = Solve(challenge, c => c with { Salt = c.Salt[..c.Salt.IndexOf('?', StringComparison.Ordinal)] + "?expires=9999999999" });

        Assert.False(altcha.Verify(payload));
    }

    [Fact]
    public void A_challenge_signed_with_another_key_is_rejected()
    {
        var other = Create(key: "another-key");
        var altcha = Create();

        Assert.False(altcha.Verify(Solve(other.CreateChallenge())));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("e30=")]
    public void Garbage_is_rejected(string? payload) => Assert.False(Create().Verify(payload));

    [Fact]
    public void When_disabled_everything_verifies()
    {
        var altcha = Create(enabled: false);

        Assert.False(altcha.Enabled);
        Assert.True(altcha.Verify(null));
        Assert.True(altcha.Verify("garbage"));
    }
}
