using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ams.Identity.Domain;

/// <summary>RFC 6238 time-based one-time passwords (HMAC-SHA1, 6 digits, 30 s steps: what every authenticator app supports) and RFC 4648 Base32.</summary>
internal static class Totp
{
    public const int Digits = 6;
    public const int StepSeconds = 30;
    public const int SecretBytes = 20;

    /// <summary>Steps accepted on each side of the current one (clock drift of +-30 s).</summary>
    public const int Window = 1;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string GenerateSecret() => Base32Encode(RandomNumberGenerator.GetBytes(SecretBytes));

    public static long StepOf(DateTimeOffset moment) => moment.ToUnixTimeSeconds() / StepSeconds;

    // RFC 6238 mandates HMAC-SHA1 for compatibility with every authenticator app; HMAC-SHA1 is not affected by the SHA-1 collision weaknesses.
#pragma warning disable CA5350
    public static string Compute(string base32Secret, long step)
    {
        var key = Base32Decode(base32Secret);
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(key, counter, hash);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }
#pragma warning restore CA5350

    /// <summary>
    /// Checks <paramref name="code"/> against the steps around <paramref name="now"/>. Returns the matching step, or null when it does not
    /// match or the step is not newer than <paramref name="lastAcceptedStep"/> (a code is single use).
    /// </summary>
    public static long? Verify(string base32Secret, string? code, DateTimeOffset now, long? lastAcceptedStep)
    {
        var normalised = NormaliseCode(code);
        if (normalised is null)
        {
            return null;
        }

        var current = StepOf(now);
        long? match = null;
        for (var step = current - Window; step <= current + Window; step++)
        {
            // Always evaluate every step: constant work, constant-time comparison.
            var equal = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Compute(base32Secret, step)), Encoding.ASCII.GetBytes(normalised));
            if (equal && (lastAcceptedStep is null || step > lastAcceptedStep))
            {
                match = step;
            }
        }

        return match;
    }

    /// <summary>Six digits, ignoring spaces and dashes; null for anything else.</summary>
    public static string? NormaliseCode(string? code)
    {
        if (code is null || code.Length > 20)
        {
            return null;
        }

        var digits = new string([.. code.Where(c => c is not (' ' or '-'))]);
        return digits.Length == Digits && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    /// <summary>The <c>otpauth://</c> URI authenticator apps import (usually through a QR code rendered by the client).</summary>
    public static string OtpAuthUri(string issuer, string accountLabel, string base32Secret) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(accountLabel)}?secret={base32Secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}");

    public static string Base32Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return sb.ToString();
    }

    public static byte[] Base32Decode(string text)
    {
        var output = new List<byte>(text.Length * 5 / 8);
        var buffer = 0;
        var bits = 0;
        foreach (var c in text.TrimEnd('='))
        {
            var value = Alphabet.IndexOf(char.ToUpperInvariant(c), StringComparison.Ordinal);
            if (value < 0)
            {
                throw new FormatException("Invalid Base32 character.");
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. output];
    }
}
