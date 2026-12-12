using System.Text.Json;
using Presence.Security;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// The webhooks of the configuration before the webhook list, read once to
/// seed <see cref="WebhookStore"/>: DISCORD_WEBHOOK_URL as "Default", then each
/// account's own webhook, named after the account.
/// </summary>
internal static class LegacyWebhooks
{
    public const string DefaultName = "Default";

    private const string UsernameField = "username";
    private const string WebhookField = "discordWebhookUrl";

    public static IEnumerable<(string Name, string Url)> Read(
        string? globalUrl, string accountsPath, SecretCipher cipher, ILogger logger)
    {
        if (globalUrl is not null)
        {
            yield return (DefaultName, globalUrl);
        }

        foreach ((string username, string stored) in AccountWebhooks(accountsPath, logger))
        {
            if (cipher.Unprotect(stored) is { } url)
            {
                yield return (username, url);
            }
        }
    }

    /// <summary>Username and stored (encrypted) webhook of each account of accounts.json that has one.</summary>
    private static List<(string Username, string Stored)> AccountWebhooks(string accountsPath, ILogger logger)
    {
        List<(string Username, string Stored)> found = [];

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(accountsPath));

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return found;
            }

            foreach (JsonElement account in document.RootElement.EnumerateArray())
            {
                if (WebhookOf(account) is { } webhook)
                {
                    found.Add(webhook);
                }
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // No account store yet: nothing to import.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.Warning(exception, "Could not read the account webhooks of {Path}; none imported", accountsPath);
        }

        return found;
    }

    /// <summary>The store reads its fields ignoring case, so this does too.</summary>
    private static (string Username, string Stored)? WebhookOf(JsonElement account)
    {
        if (account.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? username = null;
        string? stored = null;

        foreach (JsonProperty property in account.EnumerateObject().Where(candidate => candidate.Value.ValueKind == JsonValueKind.String))
        {
            if (string.Equals(property.Name, UsernameField, StringComparison.OrdinalIgnoreCase))
            {
                username = property.Value.GetString();
            }
            else if (string.Equals(property.Name, WebhookField, StringComparison.OrdinalIgnoreCase))
            {
                stored = property.Value.GetString();
            }
        }

        return username is not null && stored is not null ? (username, stored) : null;
    }
}
