namespace Presence.Configuration;

/// <summary>
/// Immutable runtime configuration (paths and timings), sourced from environment variables.
/// Accounts themselves live in the account store and are managed through the web UI.
/// </summary>
public sealed record PresenceOptions
{
    public required string TokenDirectory { get; init; }

    public required string AccountsPath { get; init; }

    public required string ImagesDirectory { get; init; }

    public required string StatsPath { get; init; }

    /// <summary>Disk cache for the full Steam app list backing the game catalog.</summary>
    public required string CatalogPath { get; init; }

    /// <summary>Disk cache for the games Steam is currently giving away.</summary>
    public required string FreeGamesPath { get; init; }

    /// <summary>Disk cache for the giveaways on other launchers (Epic Games Store).</summary>
    public required string OtherStoresFreeGamesPath { get; init; }

    public string? DiscordWebhookUrl { get; init; }

    /// <summary>Key material for encrypting secrets at rest. Null = the generated key in <see cref="SecretsKeyPath"/>.</summary>
    public string? SecretsKey { get; init; }

    public string SecretsKeyPath { get; init; } = "/data/secrets.key";

    /// <summary>Hashes of the login session tokens.</summary>
    public string SessionsPath { get; init; } = "/data/sessions.json";

    /// <summary>
    /// Initial state of the free-games auto-claim. Only used the first time —
    /// after that the toggle from the dashboard wins, and is kept on disk.
    /// </summary>
    public bool AutoClaimFreeGames { get; init; }

    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Delay between account start-ups, to avoid hammering Steam logon servers.</summary>
    public TimeSpan StartStagger { get; init; } = TimeSpan.FromSeconds(3);

    public static PresenceOptions FromEnvironment() => new()
    {
        TokenDirectory = Environment.GetEnvironmentVariable("TOKEN_DIR") ?? "/data/tokens",
        AccountsPath = Environment.GetEnvironmentVariable("ACCOUNTS_PATH") ?? "/data/accounts.json",
        ImagesDirectory = Environment.GetEnvironmentVariable("IMAGES_DIR") ?? "/data/images",
        StatsPath = Environment.GetEnvironmentVariable("STATS_PATH") ?? "/data/stats.json",
        CatalogPath = Environment.GetEnvironmentVariable("CATALOG_PATH") ?? "/data/app-catalog.json",
        FreeGamesPath = Environment.GetEnvironmentVariable("FREE_GAMES_PATH") ?? "/data/free-games.json",
        OtherStoresFreeGamesPath =
            Environment.GetEnvironmentVariable("OTHER_STORES_FREE_GAMES_PATH") ?? "/data/free-games-other-stores.json",
        DiscordWebhookUrl = Environment.GetEnvironmentVariable("DISCORD_WEBHOOK_URL"),
        SecretsKey = Environment.GetEnvironmentVariable("PRESENCE_SECRETS_KEY"),
        AutoClaimFreeGames =
            Environment.GetEnvironmentVariable("AUTO_CLAIM_FREE_GAMES") is "1" or "true" or "TRUE",
    };
}
