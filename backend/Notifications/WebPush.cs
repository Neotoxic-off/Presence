using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Presence.Notifications;

/// <summary>
/// Web Push with .NET primitives only: message encryption (RFC 8291, the
/// aes128gcm content coding of RFC 8188) and the VAPID authorization (RFC 8292).
/// Keys are P-256 points in uncompressed form, base64url on the wire.
/// </summary>
internal static class WebPush
{
    public const int PublicKeyLength = 65;
    public const int PrivateKeyLength = 32;
    public const int AuthSecretLength = 16;

    /// <summary>The body push services accept is 4096 bytes: header and tag included.</summary>
    public const int MaxPlaintextLength = 4096 - HeaderLength - TagLength - 1;

    /// <summary>The <c>sub</c> claim: a contact is required, and nothing here should identify the instance.</summary>
    public const string VapidSubject = "mailto:presence@example.com";

    private const int SaltLength = 16;
    private const int RecordSize = 4096;
    private const int HeaderLength = SaltLength + sizeof(uint) + 1 + PublicKeyLength;
    private const int TagLength = 16;
    private const int KeyLength = 16;
    private const int NonceLength = 12;
    private const int MaxEncodedKeyLength = 256;
    private const byte LastRecordDelimiter = 0x02;
    private const byte UncompressedPoint = 0x04;

    /// <summary>RFC 8292 caps it at 24 hours; a new token is signed for every message anyway.</summary>
    private static readonly TimeSpan VapidLifetime = TimeSpan.FromHours(12);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The body for one subscription, with a fresh salt and sender key.</summary>
    public static byte[] Encrypt(byte[] plaintext, byte[] userAgentPublicKey, byte[] authSecret)
    {
        using var sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Encrypt(plaintext, userAgentPublicKey, authSecret, sender, RandomNumberGenerator.GetBytes(SaltLength));
    }

    /// <summary>The body for <paramref name="sender"/> and <paramref name="salt"/>: header, then one record.</summary>
    public static byte[] Encrypt(byte[] plaintext, byte[] userAgentPublicKey, byte[] authSecret, ECDiffieHellman sender, byte[] salt)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(plaintext.Length, MaxPlaintextLength);

        byte[] senderPublicKey = PublicKeyOf(sender);
        byte[] ecdhSecret;
        using (ECDiffieHellman receiver = ImportPublicKey(userAgentPublicKey))
        {
            ecdhSecret = sender.DeriveRawSecretAgreement(receiver.PublicKey);
        }

        byte[] keyInfo = [.. "WebPush: info\0"u8, .. userAgentPublicKey, .. senderPublicKey];
        byte[] inputKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdhSecret, 32, authSecret, keyInfo);
        byte[] pseudorandomKey = HKDF.Extract(HashAlgorithmName.SHA256, inputKey, salt);
        byte[] contentKey = HKDF.Expand(HashAlgorithmName.SHA256, pseudorandomKey, KeyLength, [.. "Content-Encoding: aes128gcm\0"u8]);
        byte[] nonce = HKDF.Expand(HashAlgorithmName.SHA256, pseudorandomKey, NonceLength, [.. "Content-Encoding: nonce\0"u8]);

        byte[] record = [.. plaintext, LastRecordDelimiter];
        byte[] body = new byte[HeaderLength + record.Length + TagLength];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(SaltLength), RecordSize);
        body[SaltLength + sizeof(uint)] = PublicKeyLength;
        senderPublicKey.CopyTo(body, SaltLength + sizeof(uint) + 1);

        using AesGcm aes = new(contentKey, TagLength);
        aes.Encrypt(
            nonce,
            record,
            body.AsSpan(HeaderLength, record.Length),
            body.AsSpan(HeaderLength + record.Length, TagLength));
        return body;
    }

    /// <summary>The <c>Authorization</c> header value for a message to <paramref name="endpoint"/>.</summary>
    public static string VapidAuthorization(Uri endpoint, ECDsa signer, DateTimeOffset now)
    {
        string header = Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8);
        VapidClaims claims = new(endpoint.GetLeftPart(UriPartial.Authority), (now + VapidLifetime).ToUnixTimeSeconds(), VapidSubject);
        string signingInput = $"{header}.{Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims, JsonOptions))}";

        // JWS ES256 wants r || s, not the DER sequence.
        byte[] signature = signer.SignData(
            Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        return $"vapid t={signingInput}.{Base64Url.EncodeToString(signature)}, k={Base64Url.EncodeToString(PublicKeyOf(signer))}";
    }

    /// <summary>The uncompressed point 0x04 || X || Y.</summary>
    public static byte[] PublicKeyOf(ECAlgorithm key)
    {
        ECPoint point = key.ExportParameters(includePrivateParameters: false).Q;
        return [UncompressedPoint, .. point.X ?? [], .. point.Y ?? []];
    }

    public static ECPoint PointOf(byte[] publicKey) => new() { X = publicKey[1..33], Y = publicKey[33..] };

    /// <summary>True for an uncompressed point on P-256.</summary>
    public static bool IsPublicKey([NotNullWhen(true)] byte[]? key)
    {
        if (key is not { Length: PublicKeyLength } || key[0] != UncompressedPoint)
        {
            return false;
        }

        try
        {
            using ECDiffieHellman imported = ImportPublicKey(key);
            return true;
        }
        // Windows reports a point off the curve as an unsupported platform.
        catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The bytes of a base64url value, or null when it is not one.</summary>
    public static byte[]? Decode(string? value) =>
        value is not null && value.Length <= MaxEncodedKeyLength && Base64Url.IsValid(value)
            ? Base64Url.DecodeFromChars(value)
            : null;

    private static ECDiffieHellman ImportPublicKey(byte[] publicKey) =>
        ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = PointOf(publicKey) });

    private sealed record VapidClaims(string Aud, long Exp, string Sub);
}
