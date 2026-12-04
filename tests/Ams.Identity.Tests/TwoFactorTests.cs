using System.Text;
using Ams.Identity.Auth;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace Ams.Identity.Tests;

public class TotpTests
{
    // RFC 6238 appendix B, SHA-1 secret "12345678901234567890" (last 6 digits of the 8-digit reference values).
    private static readonly string Secret = Totp.Base32Encode(Encoding.ASCII.GetBytes("12345678901234567890"));

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Matches_the_rfc_6238_test_vectors(long unixSeconds, string expected) =>
        Assert.Equal(expected, Totp.Compute(Secret, unixSeconds / Totp.StepSeconds));

    [Fact]
    public void Base32_round_trips_and_matches_rfc_4648()
    {
        Assert.Equal("MZXW6YTBOI", Totp.Base32Encode("foobar"u8));
        Assert.Equal("foobar", Encoding.ASCII.GetString(Totp.Base32Decode("MZXW6YTBOI======")));
        var random = Totp.GenerateSecret();
        Assert.Equal(32, random.Length);
        Assert.Equal(random, Totp.Base32Encode(Totp.Base32Decode(random)));
    }

    [Fact]
    public void Accepts_one_step_of_drift_but_not_two()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepOf(now);
        Assert.Equal(step, Totp.Verify(Secret, Totp.Compute(Secret, step), now, null));
        Assert.Equal(step - 1, Totp.Verify(Secret, Totp.Compute(Secret, step - 1), now, null));
        Assert.Equal(step + 1, Totp.Verify(Secret, Totp.Compute(Secret, step + 1), now, null));
        Assert.Null(Totp.Verify(Secret, Totp.Compute(Secret, step - 2), now, null));
        Assert.Null(Totp.Verify(Secret, Totp.Compute(Secret, step + 2), now, null));
    }

    [Fact]
    public void A_code_cannot_be_used_twice()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepOf(now);
        var code = Totp.Compute(Secret, step);
        Assert.Null(Totp.Verify(Secret, code, now, step));
        Assert.Null(Totp.Verify(Secret, Totp.Compute(Secret, step - 1), now, step));
        Assert.Equal(step + 1, Totp.Verify(Secret, Totp.Compute(Secret, step + 1), now, step));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    [InlineData("12345678901234567890123")]
    public void Malformed_codes_are_rejected(string? code) =>
        Assert.Null(Totp.Verify(Secret, code, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), null));

    [Fact]
    public void Codes_may_be_typed_with_a_space()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var code = Totp.Compute(Secret, Totp.StepOf(now));
        Assert.NotNull(Totp.Verify(Secret, code[..3] + " " + code[3..], now, null));
    }

    [Fact]
    public void The_otpauth_uri_carries_secret_issuer_and_encoded_label()
    {
        var uri = Totp.OtpAuthUri("AMS", "ana+x@example.test", "ABCDEFGH");
        Assert.StartsWith("otpauth://totp/AMS:ana%2Bx%40example.test?", uri, StringComparison.Ordinal);
        Assert.Contains("secret=ABCDEFGH", uri, StringComparison.Ordinal);
        Assert.Contains("issuer=AMS", uri, StringComparison.Ordinal);
        Assert.Contains("digits=6", uri, StringComparison.Ordinal);
        Assert.Contains("period=30", uri, StringComparison.Ordinal);
    }
}

public class RecoveryCodeTests
{
    [Fact]
    public void Codes_are_twelve_unambiguous_characters_in_three_groups()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => RecoveryCodes.Generate()).ToArray();
        Assert.Equal(codes.Length, codes.Distinct().Count());
        Assert.All(codes, c =>
        {
            Assert.Matches("^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$", c);
            Assert.NotNull(RecoveryCodes.Normalise(c));
        });
    }

    [Fact]
    public void Normalise_ignores_case_dashes_and_spaces_and_rejects_the_rest()
    {
        Assert.Equal("ABCDEFGHJKLM", RecoveryCodes.Normalise("abcd-efgh jklm"));
        Assert.Null(RecoveryCodes.Normalise("ABCD-EFGH-JKL"));
        Assert.Null(RecoveryCodes.Normalise("ABCD-EFGH-JKL0"));
        Assert.Null(RecoveryCodes.Normalise("123456"));
        Assert.Null(RecoveryCodes.Normalise(null));
    }

    [Fact]
    public void The_hash_is_a_hex_sha256_that_does_not_contain_the_code()
    {
        var hash = RecoveryCodes.Hash("ABCDEFGHJKLM");
        Assert.Equal(64, hash.Length);
        Assert.DoesNotContain("ABCDEFGHJKLM", hash, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(TokenHasher.Hash("ABCDEFGHJKLM"), hash);
    }
}

public class LoginTicketTests
{
    private static ApplicationCredential Credential(string stamp = "stamp-1") => new() { SecurityStamp = stamp };

    [Fact]
    public void A_ticket_round_trips_with_the_remember_flag_and_return_url_even_with_pipes()
    {
        var service = new LoginTicketService(new EphemeralDataProtectionProvider());
        var credential = Credential();
        var payload = service.Read(service.Create(credential, true, "/cuenta?a=1|2"));
        Assert.NotNull(payload);
        Assert.Equal(credential.Id, payload.CredentialId);
        Assert.Equal("stamp-1", payload.Stamp);
        Assert.True(payload.RememberMe);
        Assert.Equal("/cuenta?a=1|2", payload.ReturnUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    public void Garbage_is_not_a_ticket(string? ticket) =>
        Assert.Null(new LoginTicketService(new EphemeralDataProtectionProvider()).Read(ticket));

    [Fact]
    public void A_tampered_ticket_or_one_from_another_key_ring_is_rejected()
    {
        var service = new LoginTicketService(new EphemeralDataProtectionProvider());
        var ticket = service.Create(Credential(), false, "/");
        Assert.Null(service.Read(ticket[..^2] + (ticket[^1] == 'A' ? "BB" : "AA")));
        Assert.Null(new LoginTicketService(new EphemeralDataProtectionProvider()).Read(ticket));
    }
}
