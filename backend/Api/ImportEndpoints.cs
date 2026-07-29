using System.Text.Json;
using System.Text.Json.Serialization;
using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

/// <summary>One account to create, as parsed from a CSV line or a maFile.</summary>
public sealed record ImportEntry(
    string Username,
    string? Password,
    string? SharedSecret);

/// <summary>
/// Raw import payload: CSV lines, one or several maFiles pasted together, or a
/// mix. Parsing happens server-side so the same rules apply to every client.
/// </summary>
public sealed record ImportRequest(string? Text, bool? AutoStart);

public sealed record ImportOutcome(string Username, string Status, string? Detail);

public sealed record ImportResponse(int Created, int Skipped, IReadOnlyList<ImportOutcome> Results);

public static class ImportEndpoints
{
    private const int MaxAccounts = 200;

    public static void MapImportEndpoints(this WebApplication app)
    {
        app.MapPost("/api/accounts/import", (
            ImportRequest request,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            if (string.IsNullOrWhiteSpace(request.Text))
            {
                return Results.BadRequest(new { error = "nothing to import" });
            }

            IReadOnlyList<ImportEntry> entries = ImportParser.Parse(request.Text);

            if (entries.Count == 0)
            {
                return Results.BadRequest(new
                {
                    error = "no account found — expected 'username,password,shared_secret' lines or maFile JSON",
                });
            }

            List<ImportOutcome> results = [];
            int created = 0;

            foreach (ImportEntry entry in entries.Take(MaxAccounts))
            {
                if (repository.Get(entry.Username) is not null)
                {
                    results.Add(new ImportOutcome(entry.Username, "skipped", "already exists"));
                    continue;
                }

                repository.Upsert(new AccountRecord
                {
                    Username = entry.Username,
                    Password = entry.Password,
                    SharedSecret = entry.SharedSecret,
                    // Games are picked afterwards, like the one-by-one flow.
                    AppId = 0,
                    AutoStart = request.AutoStart ?? false,
                });

                created++;
                results.Add(new ImportOutcome(
                    entry.Username,
                    "created",
                    entry.SharedSecret is null ? "no shared secret — Steam Guard will be manual" : null));
            }

            if (entries.Count > MaxAccounts)
            {
                results.Add(new ImportOutcome(
                    $"+{entries.Count - MaxAccounts} more",
                    "skipped",
                    $"import is capped at {MaxAccounts} accounts per call"));
            }

            return Results.Ok(new ImportResponse(created, results.Count - created, results));
        });
    }
}

/// <summary>
/// Turns pasted text into accounts. Two shapes are understood, and they can be
/// mixed in one paste:
/// <list type="bullet">
/// <item>CSV: <c>username,password,shared_secret</c> (password and secret optional)</item>
/// <item>maFile JSON: an object (or array of objects) with <c>account_name</c>
/// and <c>shared_secret</c> — maFiles carry no password, so a CSV line for the
/// same user fills it in.</item>
/// </list>
/// </summary>
public static class ImportParser
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<ImportEntry> Parse(string text)
    {
        Dictionary<string, ImportEntry> byUser = new(StringComparer.OrdinalIgnoreCase);

        foreach (ImportEntry entry in ParseMaFiles(text).Concat(ParseCsv(text)))
        {
            byUser[entry.Username] = byUser.TryGetValue(entry.Username, out ImportEntry? existing)
                // Later lines only fill the gaps: a maFile has the secret, a CSV
                // line has the password, and together they make one account.
                ? existing with
                {
                    Password = existing.Password ?? entry.Password,
                    SharedSecret = existing.SharedSecret ?? entry.SharedSecret,
                }
                : entry;
        }

        return byUser.Values.ToList();
    }

    private static IEnumerable<ImportEntry> ParseMaFiles(string text)
    {
        foreach (string block in JsonBlocks(text))
        {
            List<MaFile>? files = TryReadMaFiles(block);

            foreach (MaFile file in files ?? [])
            {
                if (!string.IsNullOrWhiteSpace(file.AccountName))
                {
                    yield return new ImportEntry(
                        file.AccountName.Trim(),
                        null,
                        string.IsNullOrWhiteSpace(file.SharedSecret) ? null : file.SharedSecret.Trim());
                }
            }
        }
    }

    private static List<MaFile>? TryReadMaFiles(string block)
    {
        try
        {
            return block.StartsWith('[')
                ? JsonSerializer.Deserialize<List<MaFile>>(block, JsonOptions)
                : JsonSerializer.Deserialize<MaFile>(block, JsonOptions) is { } single
                    ? [single]
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Splits the paste into top-level JSON documents by brace depth, so several
    /// maFiles concatenated back to back each parse on their own.
    /// </summary>
    private static IEnumerable<string> JsonBlocks(string text)
    {
        int depth = 0;
        int start = -1;
        bool inString = false;
        bool escaped = false;

        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];

            if (inString)
            {
                inString = escaped || character != '"';
                escaped = !escaped && character == '\\';
                continue;
            }

            switch (character)
            {
                case '"':
                    inString = true;
                    break;
                case '{' or '[':
                    if (depth++ == 0)
                    {
                        start = index;
                    }

                    break;
                case '}' or ']':
                    if (--depth == 0 && start >= 0)
                    {
                        yield return text[start..(index + 1)];
                        start = -1;
                    }

                    depth = Math.Max(0, depth);
                    break;
            }
        }
    }

    private static IEnumerable<ImportEntry> ParseCsv(string text)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim().TrimEnd(',');

            // Skip blanks, comments and the header row.
            if (line.Length == 0
                || line.StartsWith('#')
                || line.StartsWith("username", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] parts = line.Split(line.Contains(';') ? ';' : ',');
            string username = parts[0].Trim();

            // Anything that isn't a Steam login is JSON left over from a maFile
            // in the same paste, or punctuation — not an account.
            if (!IsPlausibleUsername(username))
            {
                continue;
            }

            yield return new ImportEntry(
                username,
                parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : null,
                parts.Length > 2 && parts[2].Trim().Length > 0 ? parts[2].Trim() : null);
        }
    }

    /// <summary>Steam logins are 3-64 chars of letters, digits, '_' or '-'.</summary>
    private static bool IsPlausibleUsername(string value) =>
        value.Length is >= 3 and <= 64
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private sealed record MaFile(
        [property: JsonPropertyName("account_name")] string? AccountName,
        [property: JsonPropertyName("shared_secret")] string? SharedSecret);
}
