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
        { "Main", "https://discord.com/api/webhooks/1/" + new string('t', WebhookRules.MaxUrlLength - 35), null },
        { string.Empty, Url, WebhookStore.NameError },
        { new string('n', WebhookStore.MaxNameLength + 1), Url, WebhookStore.NameError },
        { "Main", "https://discord.com/api/webhooks/1/" + new string('t', WebhookRules.MaxUrlLength - 34), DiscordWebhook.UrlError },
        { "Main", "http://discord.com/api/webhooks/1/token", DiscordWebhook.UrlError },
        { "Main", "https://evil.example/api/webhooks/1/token", DiscordWebhook.UrlError },
        { "Main", "https://discord.com/api/other/1/token", DiscordWebhook.UrlError },
        { "Main", "not a url", DiscordWebhook.UrlError },
        { "Main", string.Empty, DiscordWebhook.UrlError },
    };

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Problem_ChecksTheNameLengthAndThatTheUrlIsADiscordWebhook(string name, string url, string? expected)
    {
        Assert.Equal(expected, WebhookStore.Problem(WebhookKind.Discord, name, new WebhookSettings(Url: url)));
    }

    [Fact]
    public void Add_ThenANewInstance_ReadsTheSameWebhookWithoutTheUrlInClear()
    {
        Webhook added = Open().AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");

        WebhookStore reopened = Open();

        Assert.Equal(added, Assert.Single(reopened.GetAll()));
        Assert.Equal(("Main", "discord.com/…/6789", ManualClock.Start), (added.Name, added.Hint, added.CreatedAt));
        Assert.Equal(Url, reopened.Decrypt(added)?.Settings.Url);
        string json = File.ReadAllText(StorePath);
        Assert.DoesNotContain("SECRET-TOKEN", json, StringComparison.Ordinal);
        Assert.DoesNotContain("api/webhooks", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_WithAnInvalidUrl_Throws()
    {
        Assert.Throws<ArgumentException>(() => Open().AddDiscord("Main", "https://evil.example/api/webhooks/1/x"));
    }

    [Fact]
    public void Add_WhenTheListIsFull_SaysSoAndKeepsTheList()
    {
        WebhookStore store = Open();
        for (int index = 0; index < WebhookStore.MaxCount; index++)
        {
            _ = store.AddDiscord($"Hook {index}", Url);
        }

        (WebhookChange change, Webhook? added) = store.AddDiscord("One more", OtherUrl);

        Assert.Equal((WebhookChange.Full, null), (change, added));
        Assert.Equal(WebhookStore.MaxCount, Open().GetAll().Count);
    }

    [Fact]
    public void Remove_OfAStoredWebhook_DeletesItFromDisk()
    {
        WebhookStore store = Open();
        Webhook added = store.AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");

        WebhookChange removed = store.Remove(added.Id);

        Assert.Equal(WebhookChange.Done, removed);
        Assert.Empty(Open().GetAll());
    }

    [Fact]
    public void Remove_OfAnUnknownId_ReturnsFalse()
    {
        WebhookStore store = Open();
        _ = store.AddDiscord("Main", Url);

        Assert.Equal(WebhookChange.NotFound, store.Remove("unknown"));
        Assert.Single(Open().GetAll());
    }

    [Fact]
    public void Targets_WithAnotherSecretsKey_SkipsTheWebhooksItCannotDecrypt()
    {
        _ = Open().AddDiscord("Main", Url);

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
        _ = Open().AddDiscord("Main", Url);

        stale.Reload();

        Assert.Single(stale.GetAll());
    }

    [Fact]
    public void Add_IntoAMissingFolder_CreatesIt()
    {
        string nested = Path.Combine(_directory, "a", "webhooks.json");

        _ = new WebhookStore(nested, new SecretCipher("test-key", Logger.None), _clock, Logger.None).AddDiscord("Main", Url);

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Add_WhenTheFileCannotBeWritten_SaysSoAndKeepsTheListUnchanged()
    {
        WebhookStore store = new(_directory, new SecretCipher("test-key", Logger.None), _clock, Logger.None);

        (WebhookChange change, Webhook? added) = store.AddDiscord("Main", Url);

        Assert.Equal((WebhookChange.NotSaved, null), (change, added));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void Remove_WhenTheFileCannotBeWritten_SaysSoAndKeepsTheWebhook()
    {
        WebhookStore store = Open();
        Webhook added = store.AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");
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

    [Fact]
    public void Load_OfTheFormatBeforeIntegrations_KeepsEachWebhookAsAnEnabledDiscordIntegration()
    {
        SecretCipher cipher = new("test-key", Logger.None);
        File.WriteAllText(
            StorePath,
            $$"""[{"id":"a","name":"Main","hint":"discord.com/…/6789","url":"{{cipher.Protect(Url)}}","createdAt":"2026-11-01T12:00:00Z"}]""");

        WebhookStore store = Open();

        Webhook migrated = Assert.Single(store.GetAll());
        Assert.Equal(("a", WebhookKind.Discord, "Main", true), (migrated.Id, migrated.Kind, migrated.Name, migrated.Enabled));
        Assert.Equal(Url, store.Decrypt(migrated)?.Settings.Url);
        string json = File.ReadAllText(StorePath);
        Assert.Contains("\"kind\": \"discord\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"url\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-TOKEN", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_OfAnotherKind_StoresEverySettingEncrypted()
    {
        WebhookSettings settings = new(Token: "123456789:AAH-telegram_secret_token_abcdefghij", ChatId: "-100123");

        Webhook added = Open().Add(WebhookKind.Telegram, "Phone", settings).Webhook ?? throw new InvalidOperationException("not added");

        WebhookStore reopened = Open();
        Assert.Equal(settings, reopened.Decrypt(Assert.Single(reopened.GetAll()))?.Settings);
        Assert.Equal((WebhookKind.Telegram, "chat -100123"), (added.Kind, added.Hint));
        Assert.DoesNotContain("telegram_secret", File.ReadAllText(StorePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Update_RenamesAndDisablesKeepingTheSettings()
    {
        WebhookStore store = Open();
        Webhook added = store.AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");

        (WebhookChange change, Webhook? updated) = store.Update(added.Id, "Renamed", enabled: false);

        Webhook reopened = Assert.Single(Open().GetAll());
        Assert.Equal(WebhookChange.Done, change);
        Assert.Equal(updated, reopened);
        Assert.Equal(added with { Name = "Renamed", Enabled = false }, reopened);
        Assert.Equal(Url, Open().Decrypt(reopened)?.Settings.Url);
    }

    [Fact]
    public void Update_OfAnUnknownId_SaysSo()
    {
        Assert.Equal(WebhookChange.NotFound, Open().Update("unknown", "Main", enabled: true).Change);
    }

    [Fact]
    public void Update_WhenTheFileCannotBeWritten_KeepsTheIntegrationAsItWas()
    {
        WebhookStore store = Open();
        Webhook added = store.AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");
        File.Delete(StorePath);
        Directory.CreateDirectory(StorePath);

        WebhookChange change = store.Update(added.Id, "Renamed", enabled: false).Change;

        Assert.Equal(WebhookChange.NotSaved, change);
        Assert.Equal(added, Assert.Single(store.GetAll()));
    }

    [Fact]
    public void Targets_LeavesDisabledIntegrationsOut()
    {
        WebhookStore store = Open();
        Webhook disabled = store.AddDiscord("Off", Url).Webhook ?? throw new InvalidOperationException("not added");
        _ = store.AddDiscord("On", OtherUrl);
        _ = store.Update(disabled.Id, "Off", enabled: false);

        Assert.Equal(["On"], store.Targets().Select(target => target.Name));
    }

    [Fact]
    public void Targets_OfAnIntegrationItCannotDecrypt_RecordsTheFailureAsItsStatus()
    {
        Webhook added = Open().AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");
        WebhookStore other = Open(key: "another-key");

        _ = other.Targets();

        Assert.Equal(new DeliveryStatus(false, ManualClock.Start, "cannot be decrypted with the secrets key"), other.LastDelivery(added.Id));
    }

    [Fact]
    public void Targets_OfAnIntegrationWithInvalidStoredSettings_RecordsThatReasonNotADecryptionFailure()
    {
        File.WriteAllText(
            StorePath,
            """[{"id":"a","kind":"slack","name":"S","hint":"h","secret":"{\"url\":\"https://evil.example/x\"}","createdAt":"2026-12-01T12:00:00Z"}]""");
        WebhookStore store = Open();

        _ = store.Targets();

        Assert.Equal(new DeliveryStatus(false, ManualClock.Start, "has stored settings that are not valid"), store.LastDelivery("a"));
    }

    [Fact]
    public void RecordDelivery_IsKeptAcrossRestarts()
    {
        Webhook added = Open().AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");
        DeliveryStatus status = new(false, ManualClock.Start, "HTTP 404");

        Open().RecordDelivery(added.Id, status);

        Assert.Equal(status, Open().LastDelivery(added.Id));
    }

    [Fact]
    public void RecordDelivery_OfAnUnknownId_ChangesNothing()
    {
        WebhookStore store = Open();
        _ = store.AddDiscord("Main", Url);
        string before = File.ReadAllText(StorePath);

        store.RecordDelivery("unknown", new DeliveryStatus(true, ManualClock.Start, null));

        Assert.Equal(before, File.ReadAllText(StorePath));
    }

    [Fact]
    public void Remove_ForgetsTheDeliveryStatus()
    {
        WebhookStore store = Open();
        Webhook added = store.AddDiscord("Main", Url).Webhook ?? throw new InvalidOperationException("not added");
        store.RecordDelivery(added.Id, new DeliveryStatus(true, ManualClock.Start, null));

        _ = store.Remove(added.Id);

        Assert.Null(store.LastDelivery(added.Id));
    }

    [Theory]
    [InlineData("""[{"id":"a","kind":"slack","name":"S","hint":"h","secret":"{\"url\":\"https://hooks.slack.com/services/T/B/X\"}","createdAt":"2026-12-01T12:00:00Z","enabled":false}]""", nameof(WebhookKind.Slack), false)]
    [InlineData("""[{"id":"a","kind":"discord","name":"D","hint":"h","secret":"https://discord.com/api/webhooks/1/x","createdAt":"2026-12-01T12:00:00Z"}]""", nameof(WebhookKind.Discord), true)]
    public void Load_OfTheIntegrationFormat_ReadsKindAndEnabledFlag(string json, string kindName, bool enabled)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        File.WriteAllText(StorePath, json);

        WebhookStore store = Open();

        Webhook loaded = Assert.Single(store.GetAll());
        Assert.Equal((kind, enabled), (loaded.Kind, loaded.Enabled));
        Assert.NotNull(store.Decrypt(loaded));
    }

    [Theory]
    [InlineData("""[{"id":"a","kind":"carrier-pigeon","name":"S","hint":"h","secret":"x","createdAt":"2026-12-01T12:00:00Z"}]""")]
    [InlineData("""[{"id":"a","kind":3,"name":"S","hint":"h","secret":"x","createdAt":"2026-12-01T12:00:00Z"}]""")]
    public void Load_OfAnUnknownKind_StartsEmpty(string json)
    {
        File.WriteAllText(StorePath, json);

        Assert.Empty(Open().GetAll());
    }

    [Fact]
    public void Decrypt_OfSettingsThatAreNotJson_SkipsTheIntegration()
    {
        File.WriteAllText(
            StorePath,
            """[{"id":"a","kind":"slack","name":"S","hint":"h","secret":"{ not json","createdAt":"2026-12-01T12:00:00Z"}]""");
        WebhookStore store = Open();

        Assert.Null(store.Decrypt(Assert.Single(store.GetAll())));
    }

    private WebhookStore Open(string key = "test-key") =>
        new(StorePath, new SecretCipher(key, Logger.None), _clock, Logger.None);
}
