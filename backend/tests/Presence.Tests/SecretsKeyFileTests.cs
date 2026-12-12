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
}
