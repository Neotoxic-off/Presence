using Presence.Configuration;
using Xunit;

namespace Presence.Tests;

/// <summary>Environment variables to runtime options, without touching the real process environment.</summary>
public sealed class PresenceOptionsTests
{
    [Fact]
    public void FromLookup_WithNothingSet_UsesTheDataVolumeDefaults()
    {
        var options = PresenceOptions.FromLookup(_ => null);

        Assert.Equal(
            new PresenceOptions
            {
                TokenDirectory = "/data/tokens",
                AccountsPath = "/data/accounts.json",
                ImagesDirectory = "/data/images",
                StatsPath = "/data/stats.json",
                CatalogPath = "/data/app-catalog.json",
                FreeGamesPath = "/data/free-games.json",
                OtherStoresFreeGamesPath = "/data/free-games-other-stores.json",
                DiscordWebhookUrl = null,
                SecretsKey = null,
                SecretsKeyPath = "/data/secrets.key",
                SessionsPath = "/data/sessions.json",
                AutoClaimFreeGames = false,
                ReconnectDelay = TimeSpan.FromSeconds(15),
                StartStagger = TimeSpan.FromSeconds(3),
            },
            options);
    }

    [Fact]
    public void FromLookup_ReadsEveryVariable()
    {
        Dictionary<string, string> environment = new()
        {
            ["TOKEN_DIR"] = "/t",
            ["ACCOUNTS_PATH"] = "/a.json",
            ["IMAGES_DIR"] = "/i",
            ["STATS_PATH"] = "/s.json",
            ["CATALOG_PATH"] = "/c.json",
            ["FREE_GAMES_PATH"] = "/f.json",
            ["OTHER_STORES_FREE_GAMES_PATH"] = "/o.json",
            ["DISCORD_WEBHOOK_URL"] = "https://discord.com/api/webhooks/1/token",
            ["PRESENCE_SECRETS_KEY"] = "key",
            ["AUTO_CLAIM_FREE_GAMES"] = "1",
        };

        var options = PresenceOptions.FromLookup(environment.GetValueOrDefault);

        Assert.Equal(
            new PresenceOptions
            {
                TokenDirectory = "/t",
                AccountsPath = "/a.json",
                ImagesDirectory = "/i",
                StatsPath = "/s.json",
                CatalogPath = "/c.json",
                FreeGamesPath = "/f.json",
                OtherStoresFreeGamesPath = "/o.json",
                DiscordWebhookUrl = "https://discord.com/api/webhooks/1/token",
                SecretsKey = "key",
                AutoClaimFreeGames = true,
            },
            options);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("True", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void FromLookup_TurnsAutoClaimOnOnlyForOneOrTrue(string? value, bool expected)
    {
        var options = PresenceOptions.FromLookup(name => name == "AUTO_CLAIM_FREE_GAMES" ? value : null);

        Assert.Equal(expected, options.AutoClaimFreeGames);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(" https://discord.com/api/webhooks/1/token ", "https://discord.com/api/webhooks/1/token")]
    [InlineData("https://ptb.discord.com/api/webhooks/1/token", "https://ptb.discord.com/api/webhooks/1/token")]
    public void FromLookup_KeepsADiscordWebhookAndTreatsBlankAsUnset(string? value, string? expected)
    {
        var options = PresenceOptions.FromLookup(name => name == "DISCORD_WEBHOOK_URL" ? value : null);

        Assert.Equal(expected, options.DiscordWebhookUrl);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("http://discord.com/api/webhooks/1/token")]
    [InlineData("https://evil.example/api/webhooks/1/token")]
    [InlineData("https://discord.com/channels/1")]
    public void FromLookup_WithAWebhookThatIsNotDiscords_FailsWithTheVariableName(string value)
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => PresenceOptions.FromLookup(name => name == "DISCORD_WEBHOOK_URL" ? value : null));

        Assert.Equal(
            "DISCORD_WEBHOOK_URL is not a Discord webhook URL (https://discord.com/api/webhooks/...); fix it or leave it empty to turn notifications off",
            failure.Message);
    }

    [Fact]
    public void FromEnvironment_AlwaysYieldsEveryPath()
    {
        var options = PresenceOptions.FromEnvironment();

        Assert.All(
            new[] { options.TokenDirectory, options.AccountsPath, options.StatsPath, options.CatalogPath },
            path => Assert.False(string.IsNullOrEmpty(path)));
    }
}
