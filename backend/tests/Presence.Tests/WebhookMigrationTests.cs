using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Api;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The first start with the webhook list, composed as in production: the old
/// global and per-account webhooks move into the list once, and the accounts
/// lose their own field.
/// </summary>
public sealed class WebhookMigrationTests : IDisposable
{
    private const string GlobalUrl = "https://discord.com/api/webhooks/1/global";
    private const string AliceUrl = "https://discord.com/api/webhooks/2/alice";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-migration-").FullName;
    private readonly SecretCipher _cipher = new("test-key", Logger.None);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private PresenceOptions Options(string? globalUrl) => new()
    {
        TokenDirectory = Path.Combine(_directory, "tokens"),
        AccountsPath = Path.Combine(_directory, "accounts.json"),
        ImagesDirectory = Path.Combine(_directory, "images"),
        StatsPath = Path.Combine(_directory, "stats.json"),
        CatalogPath = Path.Combine(_directory, "app-catalog.json"),
        FreeGamesPath = Path.Combine(_directory, "free-games.json"),
        OtherStoresFreeGamesPath = Path.Combine(_directory, "free-games-other-stores.json"),
        DiscordWebhookUrl = globalUrl,
    };

    [Fact]
    public void FirstStart_ImportsTheGlobalAndAccountWebhooksOnceAndPurgesTheAccountField()
    {
        File.WriteAllText(
            Options(GlobalUrl).AccountsPath,
            $$"""
            [
              {"Username":"alice","DiscordWebhookUrl":"{{_cipher.Protect(AliceUrl)}}"},
              {"Username":"bob","discordWebhookUrl":"{{GlobalUrl}}"},
              {"Username":"carol","DiscordWebhookUrl":null}
            ]
            """);

        (WebhookStore webhooks, IAccountRepository accounts) = Start(GlobalUrl);

        Assert.Equal(
            [("Default", new Uri(GlobalUrl)), ("alice", new Uri(AliceUrl))],
            webhooks.Targets().Select(target => (target.Name, target.Url)));
        Assert.Equal(["alice", "bob", "carol"], accounts.GetAll().Select(account => account.Username));
        Assert.DoesNotContain("webhook", File.ReadAllText(Options(GlobalUrl).AccountsPath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LaterStart_AfterEveryWebhookWasDeleted_ImportsNothingAgain()
    {
        (WebhookStore first, _) = Start(GlobalUrl);
        Assert.Equal(WebhookChange.Done, first.Remove(Assert.Single(first.GetAll()).Id));

        (WebhookStore second, _) = Start(GlobalUrl);

        Assert.Empty(second.GetAll());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    [InlineData("""{"username":"alice"}""")]
    [InlineData("""[1,{"username":"alice","discordWebhookUrl":3}]""")]
    public void Read_WithoutUsableAccountWebhooks_ReturnsOnlyTheGlobalOne(string? accountsJson)
    {
        string accountsPath = Path.Combine(_directory, "accounts.json");
        if (accountsJson is not null)
        {
            File.WriteAllText(accountsPath, accountsJson);
        }

        IEnumerable<(string, string)> legacy = LegacyWebhooks.Read(GlobalUrl, accountsPath, _cipher, Logger.None);

        Assert.Equal([("Default", GlobalUrl)], legacy);
    }

    [Fact]
    public void Read_OfAnAccountWebhookEncryptedWithAnotherKey_LeavesItOut()
    {
        string accountsPath = Path.Combine(_directory, "accounts.json");
        string stored = new SecretCipher("another-key", Logger.None).Protect(AliceUrl);
        File.WriteAllText(accountsPath, $$"""[{"username":"alice","discordWebhookUrl":"{{stored}}"}]""");

        Assert.Empty(LegacyWebhooks.Read(null, accountsPath, _cipher, Logger.None));
    }

    private (WebhookStore Webhooks, IAccountRepository Accounts) Start(string? globalUrl)
    {
        using ServiceProvider services = new ServiceCollection()
            .AddPresenceServices(Options(globalUrl), _cipher)
            .BuildServiceProvider();

        return (services.GetRequiredService<WebhookStore>(), services.GetRequiredService<IAccountRepository>());
    }
}
