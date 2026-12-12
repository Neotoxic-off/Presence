using Presence.Notifications;
using Presence.Security;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The webhook list on a real temp folder: URLs never reach the disk in clear,
/// only real Discord webhooks get in, and the old configuration is imported once.
/// </summary>
public sealed class WebhookStoreTests : IDisposable
{
    private const string Url = "https://discord.com/api/webhooks/123456789/SECRET-TOKEN";
    private const string OtherUrl = "https://discord.com/api/webhooks/42/OTHER-TOKEN";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-webhooks-").FullName;
    private readonly ManualClock _clock = new();

    private string StorePath => Path.Combine(_directory, "webhooks.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<string, string, string?> Inputs => new()
    {
        { "Main", Url, null },
        { new string('n', WebhookStore.MaxNameLength), Url, null },
        { "Main", "https://discord.com/api/webhooks/1/" + new string('t', WebhookStore.MaxUrlLength - 35), null },
        { string.Empty, Url, WebhookStore.NameError },
        { new string('n', WebhookStore.MaxNameLength + 1), Url, WebhookStore.NameError },
        { "Main", "https://discord.com/api/webhooks/1/" + new string('t', WebhookStore.MaxUrlLength - 34), WebhookStore.UrlError },
        { "Main", "http://discord.com/api/webhooks/1/token", WebhookStore.UrlError },
        { "Main", "https://evil.example/api/webhooks/1/token", WebhookStore.UrlError },
        { "Main", "https://discord.com/api/other/1/token", WebhookStore.UrlError },
        { "Main", "not a url", WebhookStore.UrlError },
        { "Main", string.Empty, WebhookStore.UrlError },
    };

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Problem_ChecksTheNameLengthAndThatTheUrlIsADiscordWebhook(string name, string url, string? expected)
    {
        Assert.Equal(expected, WebhookStore.Problem(name, url));
    }

    [Fact]
    public void Add_ThenANewInstance_ReadsTheSameWebhookWithoutTheUrlInClear()
    {
        Webhook added = Open().Add("Main", Url).Webhook ?? throw new InvalidOperationException("not added");

        WebhookStore reopened = Open();

        Assert.Equal(added, Assert.Single(reopened.GetAll()));
        Assert.Equal(("Main", "discord.com/…/6789", ManualClock.Start), (added.Name, added.Hint, added.CreatedAt));
        Assert.Equal(new Uri(Url), reopened.Decrypt(added)?.Url);
        string json = File.ReadAllText(StorePath);
        Assert.DoesNotContain("SECRET-TOKEN", json, StringComparison.Ordinal);
        Assert.DoesNotContain("api/webhooks", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_WithAnInvalidUrl_Throws()
    {
        Assert.Throws<ArgumentException>(() => Open().Add("Main", "https://evil.example/api/webhooks/1/x"));
    }

    [Fact]
    public void Add_WhenTheListIsFull_SaysSoAndKeepsTheList()
    {
        WebhookStore store = Open();
        for (int index = 0; index < WebhookStore.MaxCount; index++)
        {
            _ = store.Add($"Hook {index}", Url);
        }

        (WebhookChange change, Webhook? added) = store.Add("One more", OtherUrl);

        Assert.Equal((WebhookChange.Full, null), (change, added));
        Assert.Equal(WebhookStore.MaxCount, Open().GetAll().Count);
    }

    [Fact]
    public void Remove_OfAStoredWebhook_DeletesItFromDisk()
    {
        WebhookStore store = Open();
        Webhook added = store.Add("Main", Url).Webhook ?? throw new InvalidOperationException("not added");

        WebhookChange removed = store.Remove(added.Id);

        Assert.Equal(WebhookChange.Done, removed);
        Assert.Empty(Open().GetAll());
    }

    [Fact]
    public void Remove_OfAnUnknownId_ReturnsFalse()
    {
        WebhookStore store = Open();
        _ = store.Add("Main", Url);

        Assert.Equal(WebhookChange.NotFound, store.Remove("unknown"));
        Assert.Single(Open().GetAll());
    }

    [Fact]
    public void Targets_WithAnotherSecretsKey_SkipsTheWebhooksItCannotDecrypt()
    {
        _ = Open().Add("Main", Url);

        Assert.Empty(Open(key: "another-key").Targets());
    }

    [Fact]
    public void Targets_OfAHandEditedFileWithAnotherHost_SkipsIt()
    {
        File.WriteAllText(
            StorePath,
            """[{"id":"a","name":"Evil","hint":"x","url":"https://evil.example/api/webhooks/1/x","createdAt":"2026-12-01T12:00:00Z"}]""");

        WebhookStore store = Open();

        Assert.Single(store.GetAll());
        Assert.Empty(store.Targets());
    }

    [Theory]
    [InlineData("[{ not json")]
    [InlineData("null")]
    [InlineData("[null,{\"id\":null}]")]
    public void Load_OfAnUnusableFile_StartsEmptyAndImportsNothing(string json)
    {
        File.WriteAllText(StorePath, json);
        WebhookStore store = Open();

        store.ImportOnce([("Default", Url)]);

        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void ImportOnce_WithoutAFile_AdoptsTheValidUniqueWebhooksUpToTheLimit()
    {
        WebhookStore store = Open();
        string longName = new('a', 64);
        IEnumerable<(string, string)> hooks = Enumerable.Range(0, 12)
            .Select(index => ($"user{index}", $"https://discord.com/api/webhooks/{index}/t"));

        store.ImportOnce([
            ("Default", Url),
            ("alice", $"  {Url}  "),
            ("bob", "https://evil.example/api/webhooks/1/x"),
            (longName, OtherUrl),
            .. hooks,
        ]);

        Assert.Equal(
            ["Default", new string('a', WebhookStore.MaxNameLength), .. Enumerable.Range(0, 8).Select(index => $"user{index}")],
            Open().GetAll().Select(webhook => webhook.Name));
    }

    [Fact]
    public void ImportOnce_WithNothingToImport_StillWritesTheFile()
    {
        Open().ImportOnce([]);

        Assert.Equal("[]", File.ReadAllText(StorePath));
    }

    [Fact]
    public void ImportOnce_OnceTheFileExists_ImportsNothingAgain()
    {
        WebhookStore first = Open();
        first.ImportOnce([("Default", Url)]);
        Assert.Equal(WebhookChange.Done, first.Remove(first.GetAll()[0].Id));

        Open().ImportOnce([("Default", Url)]);

        Assert.Empty(Open().GetAll());
    }

    [Fact]
    public void Reload_PicksUpAFileReplacedOnDisk()
    {
        WebhookStore stale = Open();
        _ = Open().Add("Main", Url);

        stale.Reload();

        Assert.Single(stale.GetAll());
    }

    [Fact]
    public void Add_IntoAMissingFolder_CreatesIt()
    {
        string nested = Path.Combine(_directory, "a", "webhooks.json");

        _ = new WebhookStore(nested, new SecretCipher("test-key", Logger.None), _clock, Logger.None).Add("Main", Url);

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Add_WhenTheFileCannotBeWritten_SaysSoAndKeepsTheListUnchanged()
    {
        WebhookStore store = new(_directory, new SecretCipher("test-key", Logger.None), _clock, Logger.None);

        (WebhookChange change, Webhook? added) = store.Add("Main", Url);

        Assert.Equal((WebhookChange.NotSaved, null), (change, added));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void Remove_WhenTheFileCannotBeWritten_SaysSoAndKeepsTheWebhook()
    {
        WebhookStore store = Open();
        Webhook added = store.Add("Main", Url).Webhook ?? throw new InvalidOperationException("not added");
        File.Delete(StorePath);
        Directory.CreateDirectory(StorePath);

        WebhookChange removed = store.Remove(added.Id);

        Assert.Equal(WebhookChange.NotSaved, removed);
        Assert.Single(store.GetAll());
    }

    [Fact]
    public void ImportOnce_PastTheLimit_WarnsWithTheNamesItSkipped()
    {
        LogCapture log = new();
        WebhookStore store = new(StorePath, new SecretCipher("test-key", Logger.None), _clock, log.Logger);

        store.ImportOnce([.. Enumerable.Range(0, 12).Select(index => ($"user{index}", $"https://discord.com/api/webhooks/{index}/secret"))]);

        string warning = Assert.Single(log.Messages(LogEventLevel.Warning));
        Assert.Contains("user10", warning, StringComparison.Ordinal);
        Assert.Contains("user11", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_AddsOnlyTheUrlsNotStoredYet_EvenOnceTheFileExists()
    {
        WebhookStore store = Open();
        store.ImportOnce([("Default", Url)]);

        store.Merge([("alice", Url), ("bob", OtherUrl)]);

        Assert.Equal(["Default", "bob"], Open().GetAll().Select(webhook => webhook.Name));
    }

    private WebhookStore Open(string key = "test-key") =>
        new(StorePath, new SecretCipher(key, Logger.None), _clock, Logger.None);
}
