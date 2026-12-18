using Presence.Notifications;

namespace Presence.Configuration;

/// <summary>
/// Immutable runtime configuration (paths and timings), sourced from environment variables.
/// Accounts themselves live in the account store and are managed through the web UI.
/// </summary>
internal sealed record PresenceOptions
{
    public required string TokenDirectory { get; init; }

    public required string AccountsPath { get; init; }

    public required string ImagesDirectory { get; init; }

    public required string StatsPath { get; init; }

    /// <summary>Disk cache for the full Steam app list backing the game catalog.</summary>
    public required string CatalogPath { get; init; }

    /// <summary>Disk cache for the games Steam is currently giving away.</summary>
    public required string FreeGamesPath { get; init; }

    /// <summary>
    /// The DISCORD_WEBHOOK_URL of older setups, imported once into the webhook
    /// list (as "Default") when <see cref="WebhooksPath"/> does not exist yet; never posted to directly.
    /// </summary>
    public string? DiscordWebhookUrl { get; init; }

    /// <summary>The Discord webhooks every notification goes to, managed from the Settings page.</summary>
    public string WebhooksPath => Path.Combine(DataDirectory, "webhooks.json");

    /// <summary>The in-app notifications (the header bell).</summary>
    public string NotificationsPath => Path.Combine(DataDirectory, "notifications.json");

    /// <summary>The first-run wizard: disclaimer accepted, setup completed.</summary>
    public string SetupPath => Path.Combine(DataDirectory, "setup.json");
    /// <summary>The people who sign in, with their roles and password hashes.</summary>
    public string UsersPath => Path.Combine(DataDirectory, "users.json");

    /// <summary>RESET_ADMIN_PASSWORD: applied once at start-up to <see cref="ResetAdminUser"/> (default: the oldest admin).</summary>
    public string? ResetAdminPassword { get; init; }

    public string? ResetAdminUser { get; init; }

    /// <summary>Per account: when it was linked and re-linked, and the sign-in each link gave.</summary>
    public string LinkHistoryPath => Path.Combine(DataDirectory, "link-history.json");

    /// <summary>Per account: the last sign-in detail change times Steam reported.</summary>
    public string CredentialChangesPath => Path.Combine(DataDirectory, "credential-changes.json");

    /// <summary>Hashes of the API tokens; never in a backup.</summary>
    public string ApiTokensPath => Path.Combine(DataDirectory, "api-tokens.json");

    /// <summary>The audit trail of writes and sign-ins; never in a backup.</summary>
    public string AuditPath => Path.Combine(DataDirectory, "audit.json");

    /// <summary>Where the files without a path setting of their own live: next to the stats.</summary>
    private string DataDirectory => Path.GetDirectoryName(StatsPath) ?? "/data";

    /// <summary>Key material for encrypting secrets at rest. Null = the generated key in <see cref="SecretsKeyPath"/>.</summary>
    public string? SecretsKey { get; init; }

    public string SecretsKeyPath { get; init; } = "/data/secrets.key";

    /// <summary>Hashes of the login session tokens.</summary>
    public string SessionsPath { get; init; } = "/data/sessions.json";

    /// <summary>Where the daily backups go; mount another disk here to survive losing the data volume.</summary>
    public string BackupDirectory { get; init; } = "/data/backups";

    /// <summary>
    /// Initial state of the free-games auto-claim. Only used the first time —
    /// after that the toggle from the dashboard wins, and is kept on disk.
    /// </summary>
    public bool AutoClaimFreeGames { get; init; }

    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Delay between account start-ups, to avoid hammering Steam logon servers.</summary>
    public TimeSpan StartStagger { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The VAPID key pair of phone notifications, the private key encrypted. Not in backups.</summary>
    public string PushKeysPath => Path.Combine(DataDirectory, "vapid.json");

    /// <summary>The phones and browsers notifications are pushed to. Not in backups.</summary>
    public string PushSubscriptionsPath => Path.Combine(DataDirectory, "push-subscriptions.json");

    public static PresenceOptions FromEnvironment() => FromLookup(Environment.GetEnvironmentVariable);

    /// <summary>Reads each setting through <paramref name="lookup"/> (variable name to value, null when unset).</summary>
    public static PresenceOptions FromLookup(Func<string, string?> lookup) => new()
    {
        TokenDirectory = lookup("TOKEN_DIR") ?? "/data/tokens",
        AccountsPath = lookup("ACCOUNTS_PATH") ?? "/data/accounts.json",
        ImagesDirectory = lookup("IMAGES_DIR") ?? "/data/images",
        StatsPath = lookup("STATS_PATH") ?? "/data/stats.json",
        CatalogPath = lookup("CATALOG_PATH") ?? "/data/app-catalog.json",
        FreeGamesPath = lookup("FREE_GAMES_PATH") ?? "/data/free-games.json",
        BackupDirectory = lookup("BACKUP_DIR") ?? "/data/backups",
        DiscordWebhookUrl = WebhookUrl(lookup("DISCORD_WEBHOOK_URL")),
        SecretsKey = lookup("PRESENCE_SECRETS_KEY"),
        ResetAdminPassword = lookup("RESET_ADMIN_PASSWORD"),
        ResetAdminUser = lookup("RESET_ADMIN_USER"),
        AutoClaimFreeGames =
            lookup("AUTO_CLAIM_FREE_GAMES") is "1" or "true" or "TRUE",
    };

    /// <summary>Same rule as the webhook list; a bad value stops the start-up instead of being imported.</summary>
    private static string? WebhookUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string url = value.Trim();

        return DiscordWebhook.IsValid(url)
            ? url
            : throw new InvalidOperationException(
                "DISCORD_WEBHOOK_URL is not a Discord webhook URL (https://discord.com/api/webhooks/...); fix it or leave it empty to turn notifications off");
    }
}
