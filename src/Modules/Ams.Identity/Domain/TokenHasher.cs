using System.Security.Cryptography;
using System.Text;

namespace Ams.Identity.Domain;

/// <summary>One-time token primitives (D-008): 32 random bytes, only the SHA-256 hash is stored.</summary>
internal static class TokenHasher
{
    public const int TokenBytes = 32;

    /// <summary>A new URL-safe random token (43 characters).</summary>
    public static string Generate() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Lower-case hex SHA-256 of the token (64 characters), the value stored in <c>token_hash</c>.</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
