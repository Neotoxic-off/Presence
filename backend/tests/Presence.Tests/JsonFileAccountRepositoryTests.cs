using Presence.Accounts;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The account store on a real temp folder: what is written comes back, secrets
/// never hit the disk in clear, and a damaged or racing store loses nothing.
/// </summary>
public sealed class JsonFileAccountRepositoryTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-accounts-").FullName;

    private static readonly AccountRecord Alice = new()
    {
        Username = "alice",
        Password = "hunter2-secret",
        SharedSecret = "c2hhcmVkLXNlY3JldA==",
        DiscordWebhookUrl = "https://discord.com/api/webhooks/1/token",
        AppId = 730,
        ExtraAppIds = [570],
        Profile = BehaviorProfile.Nerd,
        RichPresence = new Dictionary<string, string> { ["status"] = "idle" },
        GoalHoursByApp = new Dictionary<uint, double> { [730] = 12 },
        CustomGameTitle = "Idle",
        FarmCards = true,
    };

    private string StorePath => Path.Combine(_directory, "accounts.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Upsert_ThenANewInstance_ReadsTheSameRecord()
    {
        Open().Upsert(Alice);

        AccountRecord? loaded = Open().Find("alice");

        Assert.Equivalent(Alice, loaded, strict: true);
    }

    [Fact]
    public void Upsert_WithAKey_WritesNoSecretInClear()
    {
        Open().Upsert(Alice);

        string json = File.ReadAllText(StorePath);
        Assert.DoesNotContain("hunter2-secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("c2hhcmVkLXNlY3JldA==", json, StringComparison.Ordinal);
        Assert.DoesNotContain("discord.com", json, StringComparison.Ordinal);
        Assert.Equal(3, json.Split("enc:v1:").Length - 1);
    }

    [Fact]
    public void Upsert_WithoutAKey_StoresPlaintextThatReadsBack()
    {
        Open(key: null).Upsert(Alice);

        Assert.Contains("hunter2-secret", File.ReadAllText(StorePath), StringComparison.Ordinal);
        Assert.Equal("hunter2-secret", Open(key: null).Find("alice")?.Password);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("sharedSecret")]
    [InlineData("discordWebhookUrl")]
    public void Load_WithAKey_EncryptsEachSecretStillInPlaintext(string field)
    {
        File.WriteAllText(StorePath, $$"""[{"username":"alice","{{field}}":"plain-value"}]""");

        Open();

        string json = File.ReadAllText(StorePath);
        Assert.DoesNotContain("plain-value", json, StringComparison.Ordinal);
        Assert.Contains("enc:v1:", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_OfAnEncryptedStore_DoesNotRewriteIt()
    {
        Open().Upsert(Alice);
        DateTime written = File.GetLastWriteTimeUtc(StorePath);
        File.SetLastWriteTimeUtc(StorePath, written.AddHours(-1));

        Open();

        Assert.Equal(written.AddHours(-1), File.GetLastWriteTimeUtc(StorePath));
    }

    [Fact]
    public void Load_WithAnotherKey_CannotReadTheSecrets()
    {
        Open().Upsert(Alice);

        AccountRecord? loaded = Open(key: "another-key").Find("alice");

        Assert.NotNull(loaded);
        Assert.Null(loaded.Password);
        Assert.Null(loaded.SharedSecret);
        Assert.Null(loaded.DiscordWebhookUrl);
    }

    [Fact]
    public void Load_WithoutAFile_StartsEmptyAndWritesNothing()
    {
        JsonFileAccountRepository repository = Open();

        Assert.Empty(repository.GetAll());
        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public void Load_OfANullDocument_StartsEmpty()
    {
        File.WriteAllText(StorePath, "null");

        Assert.Empty(Open().GetAll());
    }

    [Fact]
    public void Load_OfACorruptFile_StartsEmptyAndKeepsTheFileAside()
    {
        File.WriteAllText(StorePath, "[{ not json");

        JsonFileAccountRepository repository = Open();
        repository.Upsert(Alice);

        Assert.Equal(["alice"], repository.GetAll().Select(account => account.Username));
        Assert.Equal("[{ not json", File.ReadAllText(StorePath + ".corrupt"));
    }

    [Theory]
    [InlineData("[null]")]
    [InlineData("""[{"username":null}]""")]
    [InlineData("""[{"appId":440}]""")]
    [InlineData("""[{"username":"../x"}]""")]
    [InlineData("""[{"username":"ab"}]""")]
    [InlineData("""[{"username":"alice"},{"username":"ALICE"}]""")]
    public void Load_OfValidJsonWithAnUnusableAccount_StartsEmptyAndKeepsTheFileAside(string json)
    {
        File.WriteAllText(StorePath, json);

        JsonFileAccountRepository repository = Open();

        Assert.Empty(repository.GetAll());
        Assert.False(File.Exists(StorePath));
        Assert.Equal(json, File.ReadAllText(StorePath + ".corrupt"));
    }

    [Fact]
    public void Load_WhenTheFileCannotBeRead_StartsEmptyAndLeavesItInPlace()
    {
        File.WriteAllText(StorePath, "[]");
        using FileStream locked = new(StorePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        JsonFileAccountRepository repository = Open();

        Assert.Empty(repository.GetAll());
        Assert.False(File.Exists(StorePath + ".corrupt"));
    }

    [Fact]
    public void Load_WhenTheBadFileCannotBeMovedAside_StartsEmptyAndNeverSavesOverIt()
    {
        File.WriteAllText(StorePath, "[null]");
        Directory.CreateDirectory(StorePath + ".corrupt");

        JsonFileAccountRepository repository = Open();
        repository.Upsert(Alice);

        Assert.Equal("[null]", File.ReadAllText(StorePath));
        Assert.Equal("alice", repository.Find("alice")?.Username);
    }

    [Fact]
    public void Reload_AfterTheBadFileWasFixed_SavesAgain()
    {
        File.WriteAllText(StorePath, "[null]");
        Directory.CreateDirectory(StorePath + ".corrupt");
        JsonFileAccountRepository repository = Open();
        File.WriteAllText(StorePath, "[]");

        repository.Reload();
        repository.Upsert(Alice);

        Assert.Equal("alice", Open().Find("alice")?.Username);
    }

    [Fact]
    public void Upsert_IntoAMissingFolder_CreatesIt()
    {
        string nested = Path.Combine(_directory, "a", "b", "accounts.json");

        new JsonFileAccountRepository(nested, Cipher("test-key"), Logger.None).Upsert(Alice);

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Upsert_WhenTheFileCannotBeWritten_KeepsTheRecordInMemory()
    {
        JsonFileAccountRepository repository = new(_directory, Cipher("test-key"), Logger.None);

        repository.Upsert(Alice);

        Assert.Equal("alice", repository.Find("alice")?.Username);
    }

    [Theory]
    [InlineData("alice")]
    [InlineData("ALICE")]
    [InlineData("Alice")]
    public void Find_IgnoresCase(string username)
    {
        JsonFileAccountRepository repository = Open();
        repository.Upsert(Alice);

        Assert.Equal("alice", repository.Find(username)?.Username);
    }

    [Fact]
    public void GetAll_IsOrderedByUsername()
    {
        JsonFileAccountRepository repository = Open();
        repository.Upsert(Alice with { Username = "carol" });
        repository.Upsert(Alice with { Username = "alice" });
        repository.Upsert(Alice with { Username = "bob" });

        Assert.Equal(["alice", "bob", "carol"], repository.GetAll().Select(account => account.Username));
    }

    [Fact]
    public void Upsert_OfAnExistingName_ReplacesTheRecord()
    {
        JsonFileAccountRepository repository = Open();
        repository.Upsert(Alice);

        repository.Upsert(Alice with { AppId = 440 });

        Assert.Equal(440u, Open().Find("alice")?.AppId);
    }

    [Fact]
    public void Delete_OfAStoredAccount_RemovesItFromDisk()
    {
        JsonFileAccountRepository repository = Open();
        repository.Upsert(Alice);

        bool removed = repository.Delete("ALICE");

        Assert.True(removed);
        Assert.Empty(Open().GetAll());
    }

    [Fact]
    public void Delete_OfAnUnknownAccount_ReturnsFalse()
    {
        JsonFileAccountRepository repository = Open();
        repository.Upsert(Alice);

        bool removed = repository.Delete("nobody");

        Assert.False(removed);
        Assert.Single(Open().GetAll());
    }

    [Fact]
    public void Reload_PicksUpAFileReplacedOnDisk()
    {
        JsonFileAccountRepository stale = Open();
        Open().Upsert(Alice);

        stale.Reload();

        Assert.NotNull(stale.Find("alice"));
    }

    [Fact]
    public async Task Upsert_FromManyThreadsAtOnce_PersistsEveryAccount()
    {
        JsonFileAccountRepository repository = Open();

        await Task.WhenAll(Enumerable.Range(0, 40).Select(index =>
            Task.Run(() => repository.Upsert(Alice with { Username = $"user{index:D2}" }))));

        Assert.Equal(40, Open().GetAll().Count);
    }

    private JsonFileAccountRepository Open(string? key = "test-key") => new(StorePath, Cipher(key), Logger.None);

    private static SecretCipher Cipher(string? key) => new(key, Logger.None);
}
