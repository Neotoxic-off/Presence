using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>Secrets at rest: readable back with the right key, never with a wrong or tampered one.</summary>
public sealed class SecretCipherTests
{
    private readonly SecretCipher _cipher = new("the-secrets-key", Logger.None);
    private readonly SecretCipher _noKey = new(null, Logger.None);

    [Theory]
    [InlineData("hunter2")]
    [InlineData("")]
    [InlineData("pässwörd ✓ with unicode")]
    public void Unprotect_OfProtect_ReturnsThePlaintext(string plaintext)
    {
        string? stored = _cipher.Protect(plaintext);

        Assert.True(SecretCipher.IsProtected(stored));
        Assert.Equal(plaintext, _cipher.Unprotect(stored));
    }

    [Fact]
    public void Protect_TheSameValueTwice_GivesDifferentBlobs()
    {
        Assert.NotEqual(_cipher.Protect("hunter2"), _cipher.Protect("hunter2"));
    }

    [Fact]
    public void Protect_AnAlreadyProtectedValue_ReturnsItUnchanged()
    {
        string? stored = _cipher.Protect("hunter2");

        Assert.Equal(stored, _cipher.Protect(stored));
    }

    [Fact]
    public void Protect_Null_ReturnsNull()
    {
        Assert.Null(_cipher.Protect(null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_WithoutKeyMaterial_CannotEncrypt(string? keyMaterial)
    {
        SecretCipher cipher = new(keyMaterial, Logger.None);

        Assert.False(cipher.CanEncrypt);
        Assert.Equal("hunter2", cipher.Protect("hunter2"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("hunter2", false)]
    [InlineData("ENC:V1:abc", false)]
    [InlineData("enc:v1:", true)]
    [InlineData("enc:v1:abc", true)]
    public void IsProtected_RecognisesTheEncryptedPrefix(string? stored, bool expected)
    {
        Assert.Equal(expected, SecretCipher.IsProtected(stored));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("legacy plaintext")]
    public void Unprotect_OfAValueThatIsNotEncrypted_ReturnsItAsIs(string? stored)
    {
        Assert.Equal(stored, _cipher.Unprotect(stored));
    }

    [Fact]
    public void Unprotect_WithoutAKey_ReturnsNull()
    {
        Assert.Null(_noKey.Unprotect(_cipher.Protect("hunter2")));
    }

    [Fact]
    public void Unprotect_WithAnotherKey_ReturnsNull()
    {
        SecretCipher other = new("another-key", Logger.None);

        Assert.Null(other.Unprotect(_cipher.Protect("hunter2")));
    }

    [Theory]
    [InlineData("enc:v1:")]
    [InlineData("enc:v1:!!not-base64!!")]
    [InlineData("enc:v1:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public void Unprotect_OfAValueTooShortOrNotBase64_ReturnsNull(string stored) =>
        Assert.Null(_cipher.Unprotect(stored));

    [Fact]
    public void Unprotect_OfATamperedBlob_ReturnsNull()
    {
        const string Prefix = "enc:v1:";
        byte[] blob = Convert.FromBase64String((_cipher.Protect("hunter2") ?? Prefix)[Prefix.Length..]);
        blob[^1] ^= 0xFF;

        Assert.Null(_cipher.Unprotect(Prefix + Convert.ToBase64String(blob)));
    }

    [Theory]
    [InlineData("enc:v1:not base64!")]
    [InlineData("enc:v1:")]
    [InlineData("enc:v1:AAAA")]
    public void Unprotect_OfAMalformedBlob_ReturnsNull(string stored)
    {
        Assert.Null(_cipher.Unprotect(stored));
    }

    [Theory]
    [InlineData(31, true)]
    [InlineData(32, false)]
    [InlineData(44, false)]
    public void WeakKeyProblem_FlagsAKeyShorterThan32Characters(int length, bool weak) =>
        Assert.Equal(weak, SecretCipher.WeakKeyProblem(new string('k', length)) is not null);
}
