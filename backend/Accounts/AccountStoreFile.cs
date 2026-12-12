using System.Text.Json;

namespace Presence.Accounts;

/// <summary>
/// The accounts in an accounts.json text, or why the text is not a usable account list.
/// <paramref name="AccountsWithRetiredSecrets"/> counts accounts still holding a
/// secret of the removed password login or their own Discord webhook (now in
/// the webhook list), which deserializing drops.
/// </summary>
internal sealed record AccountListParse(
    IReadOnlyList<AccountRecord> Accounts, string? Error, int AccountsWithRetiredSecrets = 0);

/// <summary>
/// The accounts.json format, shared by the store and the backup restore: a JSON
/// array of accounts, each with a valid Steam login that no other account uses.
/// The login names the account's token file, so an unchecked one could reach
/// outside the token folder.
/// </summary>
internal static class AccountStoreFile
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static readonly string[] RetiredSecretFields = ["password", "guardCode", "sharedSecret", "discordWebhookUrl"];

    public static AccountListParse Parse(string json)
    {
        List<AccountRecord?>? accounts;

        try
        {
            accounts = JsonSerializer.Deserialize<List<AccountRecord?>>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            return new AccountListParse([], $"not valid JSON: {exception.Message}");
        }

        // A "null" document holds no account.
        if (accounts is null)
        {
            return new AccountListParse([], null);
        }

        HashSet<string> usernames = new(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < accounts.Count; index++)
        {
            if (Problem(accounts[index], usernames) is { } problem)
            {
                return new AccountListParse([], $"account #{index + 1} {problem}");
            }
        }

        return new AccountListParse([.. accounts.OfType<AccountRecord>()], null, CountRetiredSecrets(json));
    }

    /// <summary>Accounts whose JSON still carries a password, Steam Guard code, shared secret or webhook.</summary>
    private static int CountRetiredSecrets(string json)
    {
        using var document = JsonDocument.Parse(json);

        return document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().Count(HasRetiredSecret)
            : 0;
    }

    private static bool HasRetiredSecret(JsonElement account) =>
        account.EnumerateObject().Any(property =>
            property.Value.ValueKind != JsonValueKind.Null
            && RetiredSecretFields.Contains(property.Name, StringComparer.OrdinalIgnoreCase));

    private static string? Problem(AccountRecord? account, HashSet<string> usernames)
    {
        if (account is null)
        {
            return "is null";
        }

        // JSON can hold a null username even though the type says otherwise.
        if (account.Username is not { } username || !AccountRecord.IsValidUsername(username))
        {
            return "has an invalid username";
        }

        return usernames.Add(username)
            ? null
            : "repeats the username of an earlier account (usernames ignore case)";
    }
}
