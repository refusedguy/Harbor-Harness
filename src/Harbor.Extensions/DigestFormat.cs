using System.Security.Cryptography;

namespace Harbor.Abstractions.Extensions;

/// <summary>Hex formatting for persisted SHA-256 digests with explicit case and truncation.</summary>
public static class DigestFormat
{
    public static string Hex(ReadOnlySpan<byte> digest, bool upperCase = false, int maxHexChars = 0)
    {
        int fullChars = digest.Length * 2;
        int bytes = maxHexChars > 0 && maxHexChars < fullChars ? (maxHexChars + 1) / 2 : digest.Length;
        string hex = upperCase
            ? Convert.ToHexString(digest[..bytes])
            : Convert.ToHexStringLower(digest[..bytes]);
        return maxHexChars > 0 && maxHexChars < hex.Length ? hex[..maxHexChars] : hex;
    }

    public static string Sha256(ReadOnlySpan<byte> data, bool upperCase = false, int maxHexChars = 0) =>
        Hex(SHA256.HashData(data), upperCase, maxHexChars);
}
