using Presence.Accounts;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class SecretsKeyFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-secrets-").FullName;

    private string KeyPath => Path.Combine(_directory, "data", "secrets.key");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void LoadOrCreate_WithoutAFile_GeneratesA32ByteKey()
    {
        string key = SecretsKeyFile.LoadOrCreate(KeyPath, Logger.None);

        Assert.Equal(32, Convert.FromBase64String(key).Length);
        Assert.Equal(key, File.ReadAllText(KeyPath));
    }

    [Fact]
    public void LoadOrCreate_WithAFile_ReturnsTheSameKey()
    {
        string first = SecretsKeyFile.LoadOrCreate(KeyPath, Logger.None);

        string second = SecretsKeyFile.LoadOrCreate(KeyPath, Logger.None);

        Assert.Equal(first, second);
    }

    [Fact]
    public void LoadOrCreate_WithAnEmptyFile_Throws()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath) ?? _directory);
        File.WriteAllText(KeyPath, "  ");

        Assert.Throws<InvalidOperationException>(() => SecretsKeyFile.LoadOrCreate(KeyPath, Logger.None));
    }

    [Fact]
    public void AccountStore_WrittenInPlaintext_IsEncryptedOnFirstLoadWithAKey()
    {
        string accountsPath = Path.Combine(_directory, "accounts.json");
        new JsonFileAccountRepository(accountsPath, new SecretCipher(null, Logger.None), Logger.None)
            .Upsert(new AccountRecord { Username = "alice", Password = "hunter2-plain", SharedSecret = "shared-plain" });

        SecretCipher cipher = new(SecretsKeyFile.LoadOrCreate(KeyPath, Logger.None), Logger.None);
        JsonFileAccountRepository migrated = new(accountsPath, cipher, Logger.None);

        string stored = File.ReadAllText(accountsPath);
        Assert.DoesNotContain("hunter2-plain", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("shared-plain", stored, StringComparison.Ordinal);
        Assert.Equal("hunter2-plain", migrated.Find("alice")?.Password);
    }
}
