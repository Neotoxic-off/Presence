using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Presence.Notifications;
using Xunit;

namespace Presence.Tests;

/// <summary>RFC 8291 encryption against the RFC's own example, and RFC 8292 tokens checked with the public key.</summary>
public sealed class WebPushTests
{
    // RFC 8291, section 5 and appendix A.
    private const string Plaintext = "When I grow up, I want to be a watermelon";
    private const string SenderPublic = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string SenderPrivate = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string ReceiverPublic = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string Salt = "DGv6ra1nlYgDCS1FRnbzlw";
    private const string AuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";

    private const string ExpectedBody =
        "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27ml"
        + "mlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPT"
        + "pK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Encrypt_TheRfc8291Example_GivesTheRfcBodyByteForByte()
    {
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Base64Url.DecodeFromChars(SenderPrivate),
            Q = WebPush.PointOf(Base64Url.DecodeFromChars(SenderPublic)),
        });

        byte[] body = WebPush.Encrypt(
            Encoding.ASCII.GetBytes(Plaintext),
            Base64Url.DecodeFromChars(ReceiverPublic),
            Base64Url.DecodeFromChars(AuthSecret),
            sender,
            Base64Url.DecodeFromChars(Salt));

        Assert.Equal(Base64Url.DecodeFromChars(ExpectedBody), body);
    }

    [Fact]
    public void Encrypt_WithAFreshKeyAndSalt_DecryptsBackForTheReceiver()
    {
        using var receiver = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] authSecret = RandomNumberGenerator.GetBytes(WebPush.AuthSecretLength);
        byte[] plaintext = RandomNumberGenerator.GetBytes(WebPush.MaxPlaintextLength);

        byte[] body = WebPush.Encrypt(plaintext, WebPush.PublicKeyOf(receiver), authSecret);

        Assert.Equal(plaintext, PushReceiver.Decrypt(body, receiver, authSecret));
    }

    [Fact]
    public void Encrypt_APlaintextOverTheServiceLimit_Throws()
    {
        using var receiver = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        Assert.Throws<ArgumentOutOfRangeException>(() => WebPush.Encrypt(
            new byte[WebPush.MaxPlaintextLength + 1], WebPush.PublicKeyOf(receiver), new byte[WebPush.AuthSecretLength]));
    }

    [Fact]
    public void VapidAuthorization_IsAnEs256TokenForTheEndpointOriginThatTheSentKeyVerifies()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        string header = WebPush.VapidAuthorization(new Uri("https://fcm.googleapis.com/fcm/send/abc?x=1"), signer, Now);

        string[] parts = header.Split(", k=");
        string token = parts[0]["vapid t=".Length..];
        string[] segments = token.Split('.');
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = WebPush.PointOf(Base64Url.DecodeFromChars(parts[1])),
        });
        using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(segments[1]));
        Assert.True(verifier.VerifyData(
            Encoding.ASCII.GetBytes($"{segments[0]}.{segments[1]}"),
            Base64Url.DecodeFromChars(segments[2]),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Equal("""{"typ":"JWT","alg":"ES256"}""", Encoding.UTF8.GetString(Base64Url.DecodeFromChars(segments[0])));
        Assert.Equal("https://fcm.googleapis.com", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal(Now.AddHours(12).ToUnixTimeSeconds(), claims.RootElement.GetProperty("exp").GetInt64());
        Assert.Equal(WebPush.VapidSubject, claims.RootElement.GetProperty("sub").GetString());
    }

    [Theory]
    [InlineData(ReceiverPublic, true)]
    [InlineData(AuthSecret, false)]
    [InlineData(null, false)]
    [InlineData("not base64url!", false)]
    public void IsPublicKey_AcceptsOnlyAnUncompressedP256Point(string? encoded, bool expected)
    {
        Assert.Equal(expected, WebPush.IsPublicKey(WebPush.Decode(encoded)));
    }

    [Fact]
    public void IsPublicKey_OfAPointOffTheCurve_IsFalse()
    {
        byte[] key = Base64Url.DecodeFromChars(ReceiverPublic);
        key[^1] ^= 0x01;

        Assert.False(WebPush.IsPublicKey(key));
    }

    [Fact]
    public void Decode_AnOverlongValue_IsNull()
    {
        Assert.Null(WebPush.Decode(new string('A', 257)));
    }
}

/// <summary>The user agent's side of RFC 8291, to read back what the server sent.</summary>
internal static class PushReceiver
{
    public static byte[] Decrypt(byte[] body, ECDiffieHellman receiver, byte[] authSecret)
    {
        byte[] salt = body[..16];
        int keyLength = body[20];
        byte[] senderKey = body[21..(21 + keyLength)];
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = WebPush.PointOf(senderKey),
        });
        byte[] secret = receiver.DeriveRawSecretAgreement(sender.PublicKey);
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. WebPush.PublicKeyOf(receiver), .. senderKey];
        byte[] inputKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, authSecret, keyInfo);
        byte[] pseudorandomKey = HKDF.Extract(HashAlgorithmName.SHA256, inputKey, salt);
        byte[] contentKey = HKDF.Expand(HashAlgorithmName.SHA256, pseudorandomKey, 16, [.. "Content-Encoding: aes128gcm\0"u8]);
        byte[] nonce = HKDF.Expand(HashAlgorithmName.SHA256, pseudorandomKey, 12, [.. "Content-Encoding: nonce\0"u8]);
        byte[] ciphertext = body[(21 + keyLength)..^16];
        byte[] record = new byte[ciphertext.Length];

        using AesGcm aes = new(contentKey, 16);
        aes.Decrypt(nonce, ciphertext, body[^16..], record);

        Assert.Equal(0x02, record[^1]);
        return record[..^1];
    }
}
