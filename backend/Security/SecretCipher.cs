using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace Presence.Security;

/// <summary>
/// AES-256-GCM protection for secrets at rest (refresh tokens, Discord
/// webhook URLs). The key is any non-empty string from the
/// PRESENCE_SECRETS_KEY environment variable, stretched with SHA-256.
/// Without a key everything passes through in plaintext (with a warning).
/// Stored format: "enc:v1:" + base64(nonce | ciphertext | tag).
/// </summary>
internal sealed class SecretCipher
{
    private const string Prefix = "enc:v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Shorter key material can be guessed offline from a stolen backup: SHA-256 stretches nothing.</summary>
    public const int MinKeyLength = 32;

    private readonly byte[]? _key;
    private readonly ILogger _logger;

    public SecretCipher(string? keyMaterial, ILogger logger)
    {
        _logger = logger;
        _key = string.IsNullOrWhiteSpace(keyMaterial)
            ? null
            : SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial));

        if (_key is null)
        {
            _logger.Warning(
                "PRESENCE_SECRETS_KEY is not set — refresh tokens and webhook URLs are stored in plaintext");
        }
    }

    public bool CanEncrypt => _key is not null;

    /// <summary>
    /// Why a PRESENCE_SECRETS_KEY is too weak, or null. A warning only: an
    /// install that set a short one keeps starting and reading its secrets.
    /// </summary>
    public static string? WeakKeyProblem(string keyMaterial) =>
        keyMaterial.Length < MinKeyLength
            ? $"PRESENCE_SECRETS_KEY is shorter than {MinKeyLength} characters: a stolen backup could be decrypted by guessing it. "
                + "Use a random one (openssl rand -base64 32) or unset it for the generated /data/secrets.key; "
                + "after a change, re-link the accounts and re-add the integrations, which the old key encrypted."
            : null;

    /// <summary>True when the stored value is an encrypted blob (vs legacy plaintext).</summary>
    public static bool IsProtected(string? stored) =>
        stored is not null && stored.StartsWith(Prefix, StringComparison.Ordinal);

    [return: NotNullIfNotNull(nameof(plaintext))]
    public string? Protect(string? plaintext)
    {
        if (plaintext is null || _key is null || IsProtected(plaintext))
        {
            return plaintext;
        }

        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] cipherBytes = new byte[plainBytes.Length];
        byte[] tag = new byte[TagSize];

        using AesGcm aes = new(_key, TagSize);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        byte[] blob = new byte[NonceSize + cipherBytes.Length + TagSize];
        nonce.CopyTo(blob, 0);
        cipherBytes.CopyTo(blob, NonceSize);
        tag.CopyTo(blob, NonceSize + cipherBytes.Length);

        return Prefix + Convert.ToBase64String(blob);
    }

    public string? Unprotect(string? stored)
    {
        if (stored is null || !IsProtected(stored))
        {
            return stored;
        }

        if (_key is null)
        {
            _logger.Error("Found an encrypted secret but PRESENCE_SECRETS_KEY is not set — cannot decrypt");
            return null;
        }

        string encoded = stored[Prefix.Length..];
        byte[] blob = new byte[encoded.Length];

        if (!Convert.TryFromBase64String(encoded, blob, out int length) || length < NonceSize + TagSize)
        {
            _logger.Error("A stored secret is not a valid encrypted value — cannot decrypt");
            return null;
        }

        byte[] nonce = blob[..NonceSize];
        byte[] cipherBytes = blob[NonceSize..(length - TagSize)];
        byte[] tag = blob[(length - TagSize)..length];
        byte[] plainBytes = new byte[cipherBytes.Length];

        try
        {
            using AesGcm aes = new(_key, TagSize);
            aes.Decrypt(nonce, cipherBytes, tag, plainBytes);

            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (CryptographicException exception)
        {
            _logger.Error(exception, "Could not decrypt a stored secret — was PRESENCE_SECRETS_KEY changed?");
            return null;
        }
    }
}
