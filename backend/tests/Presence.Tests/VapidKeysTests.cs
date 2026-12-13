using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Presence.Notifications;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The VAPID key pair: made once, kept encrypted, replaced only when it cannot be read.</summary>
public sealed class VapidKeysTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-vapid-").FullName;
    private readonly SecretCipher _cipher = new("test-key", Logger.None);

    private string PathOfFile => Path.Combine(_directory, "vapid.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Constructor_AfterTheFirstStart_KeepsTheSameKeyPair()
    {
        using VapidKeys first = new(PathOfFile, _cipher, Logger.None);
        using VapidKeys second = new(PathOfFile, _cipher, Logger.None);

        Assert.Equal(first.PublicKey, second.PublicKey);
        Assert.True(WebPush.IsPublicKey(WebPush.Decode(first.PublicKey)));
    }

    [Fact]
    public void Constructor_StoresThePrivateKeyEncrypted()
    {
        using VapidKeys keys = new(PathOfFile, _cipher, Logger.None);

        using var stored = JsonDocument.Parse(File.ReadAllText(PathOfFile));
        Assert.True(SecretCipher.IsProtected(stored.RootElement.GetProperty("privateKey").GetString()));
        Assert.Equal(keys.PublicKey, stored.RootElement.GetProperty("publicKey").GetString());
    }

    [Fact]
    public void Constructor_WithAnotherSecretsKey_MakesANewPair()
    {
        using VapidKeys first = new(PathOfFile, _cipher, Logger.None);
        using VapidKeys second = new(PathOfFile, new SecretCipher("another-key", Logger.None), Logger.None);

        Assert.NotEqual(first.PublicKey, second.PublicKey);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"publicKey\": \"AAAA\", \"privateKey\": \"AAAA\"}")]
    public void Constructor_WithAnUnusableFile_MakesANewPair(string content)
    {
        File.WriteAllText(PathOfFile, content);

        using VapidKeys keys = new(PathOfFile, _cipher, Logger.None);

        Assert.True(WebPush.IsPublicKey(WebPush.Decode(keys.PublicKey)));
    }

    [Fact]
    public void Constructor_WithKeysThatAreNotOnePair_MakesANewPair()
    {
        using var first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string firstPublic = Base64Url.EncodeToString(WebPush.PublicKeyOf(first));
        string secondPrivate = Base64Url.EncodeToString(second.ExportParameters(includePrivateParameters: true).D ?? []);
        File.WriteAllText(
            PathOfFile,
            JsonSerializer.Serialize(new { publicKey = firstPublic, privateKey = _cipher.Protect(secondPrivate) }));

        using VapidKeys keys = new(PathOfFile, _cipher, Logger.None);

        Assert.NotEqual(firstPublic, keys.PublicKey);
    }

    [Fact]
    public void Authorization_SendsThePublicKey()
    {
        using VapidKeys keys = new(PathOfFile, _cipher, Logger.None);

        string header = keys.Authorization(new Uri("https://web.push.apple.com/abc"), ManualClock.Start);

        Assert.StartsWith("vapid t=", header, StringComparison.Ordinal);
        Assert.EndsWith($", k={keys.PublicKey}", header, StringComparison.Ordinal);
    }
}
