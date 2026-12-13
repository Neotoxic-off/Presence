using System.Globalization;
using System.Security.Cryptography;

namespace Presence.Security;

/// <summary>
/// PBKDF2-HMAC-SHA-512 with a per-password random salt, stored as
/// <c>pbkdf2-sha512$iterations$salt$hash</c> (base64). The iteration count is
/// kept in the string, so a later raise still verifies older hashes.
/// </summary>
internal static class PasswordHasher
{
    /// <summary>OWASP Password Storage Cheat Sheet figure for PBKDF2-HMAC-SHA-512.</summary>
    public const int Iterations = 210_000;

    private const string Scheme = "pbkdf2-sha512";
    private const int SaltBytes = 16;
    private const int HashBytes = 64;

    /// <summary>A restored users.json is outside input: an absurd count would stall every sign-in.</summary>
    private const int MaxIterations = 5_000_000;

    /// <summary>Verified when the username is unknown, so a miss costs the same time as a wrong password.</summary>
    private static readonly Lazy<string> TimingDecoy = new(() => Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes))));

    public static string Hash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA512, HashBytes);

        return string.Join('$', Scheme, Iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    public static bool Verify(string password, string stored)
    {
        if (Parse(stored) is not { } parsed)
        {
            return false;
        }

        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, parsed.Salt, parsed.Iterations, HashAlgorithmName.SHA512, parsed.Hash.Length);

        return CryptographicOperations.FixedTimeEquals(actual, parsed.Hash);
    }

    /// <summary>Spends the time of a real verification and always fails.</summary>
    public static bool VerifyDecoy(string password)
    {
        Verify(password, TimingDecoy.Value);
        return false;
    }

    public static bool IsWellFormed(string? stored) => stored is not null && Parse(stored) is not null;

    private static ParsedHash? Parse(string stored)
    {
        string[] parts = stored.Split('$');

        if (parts.Length != 4
            || parts[0] != Scheme
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int iterations)
            || iterations is < 1 or > MaxIterations)
        {
            return null;
        }

        byte[] salt = new byte[SaltBytes * 2];
        byte[] hash = new byte[HashBytes * 2];

        return Convert.TryFromBase64String(parts[2], salt, out int saltLength) && saltLength >= SaltBytes
            && Convert.TryFromBase64String(parts[3], hash, out int hashLength) && hashLength >= 32
            ? new ParsedHash(iterations, salt[..saltLength], hash[..hashLength])
            : null;
    }

    private sealed record ParsedHash(int Iterations, byte[] Salt, byte[] Hash);
}
