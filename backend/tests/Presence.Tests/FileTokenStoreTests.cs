using Presence.Authentication;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The refresh token on disk: encrypted, migrated from plaintext, and never fatal to read.</summary>
public sealed class FileTokenStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-tokens-").FullName;
    private readonly SecretCipher _cipher = new("the-secrets-key", Logger.None);

    private string TokenPath => Path.Combine(_directory, "tokens", "alice.token");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Load_AfterSave_ReturnsTheToken()
    {
        FileTokenStore store = Open(_cipher);

        store.Save("refresh-token");

        Assert.Equal("refresh-token", store.Load());
    }

    [Fact]
    public void Save_WhenTheFileCannotBeWritten_ReturnsFalse()
    {
        Directory.CreateDirectory(TokenPath);

        Assert.False(Open(_cipher).Save("refresh-token"));
    }

    [Fact]
    public void Save_WritesTheTokenEncrypted()
    {
        Open(_cipher).Save("refresh-token");

        Assert.True(SecretCipher.IsProtected(File.ReadAllText(TokenPath)));
    }

    [Fact]
    public void Load_WithoutAFile_ReturnsNull()
    {
        Assert.Null(Open(_cipher).Load());
    }

    [Fact]
    public void Load_OfALegacyPlaintextToken_ReturnsItAndEncryptsTheFile()
    {
        WriteToken("legacy-token\n");

        string? token = Open(_cipher).Load();

        Assert.Equal("legacy-token", token);
        Assert.Equal("legacy-token", _cipher.Unprotect(File.ReadAllText(TokenPath)));
    }

    [Fact]
    public void Load_WithoutAKey_KeepsThePlaintextFile()
    {
        WriteToken("legacy-token");

        string? token = Open(new SecretCipher(null, Logger.None)).Load();

        Assert.Equal("legacy-token", token);
        Assert.Equal("legacy-token", File.ReadAllText(TokenPath));
    }

    [Fact]
    public void Load_OfATokenEncryptedWithAnotherKey_ReturnsNull()
    {
        Open(new SecretCipher("old-key", Logger.None)).Save("refresh-token");

        Assert.Null(Open(_cipher).Load());
    }

    [Fact]
    public void Load_WhileTheFileIsLocked_ReturnsNull()
    {
        WriteToken("refresh-token");
        using FileStream locked = new(TokenPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Null(Open(_cipher).Load());
    }

    [Fact]
    public void Save_WhenTheFolderCannotBeCreated_DoesNotThrow()
    {
        File.WriteAllText(Path.Combine(_directory, "tokens"), string.Empty);
        FileTokenStore store = Open(_cipher);

        store.Save("refresh-token");

        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_ToABareFileName_WritesWithoutCreatingAFolder()
    {
        string bareName = $"presence-token-{Guid.NewGuid():N}.token";
        FileTokenStore store = new(bareName, _cipher, Logger.None);

        store.Save("refresh-token");
        string? loaded = store.Load();
        store.Delete();

        Assert.Equal("refresh-token", loaded);
        Assert.False(File.Exists(bareName));
    }

    [Fact]
    public void Delete_RemovesTheToken()
    {
        FileTokenStore store = Open(_cipher);
        store.Save("refresh-token");

        store.Delete();

        Assert.False(File.Exists(TokenPath));
        Assert.Null(store.Load());
    }

    [Fact]
    public void Delete_WithoutAFile_DoesNotThrow()
    {
        Exception? failure = Record.Exception(() => Open(_cipher).Delete());

        Assert.Null(failure);
    }

    private FileTokenStore Open(SecretCipher cipher) => new(TokenPath, cipher, Logger.None);

    private void WriteToken(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TokenPath) ?? _directory);
        File.WriteAllText(TokenPath, content);
    }
}
