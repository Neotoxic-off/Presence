using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// One achievement of the announced game, as seen by one account: schema data
/// (name, description, artwork) merged with the account's unlock state and the
/// share of players who own it.
/// </summary>
public sealed record AchievementInfo(
    string ApiName,
    string Name,
    string? Description,
    string? Icon,
    string? IconGray,
    bool Hidden,
    bool Unlocked,
    long? UnlockedAt,
    double? GlobalPercent);

/// <summary>Unlock count for the announced game, plus the achievement being chased.</summary>
public sealed record AchievementProgress(int Unlocked, int Total, AchievementInfo? Pinned);

/// <summary>
/// Reads the achievement schema and unlock bits out of a ClientGetUserStats
/// response. The schema is a binary KeyValues blob keyed by stat id; stats of
/// type 4 are achievement bitfields and each bit is one achievement.
/// </summary>
public static class AchievementSchema
{
    public static IReadOnlyList<AchievementInfo> Parse(
        CMsgClientGetUserStatsResponse response,
        ILogger? logger = null)
    {
        if (response.schema is not { Length: > 0 } schema)
        {
            logger?.Debug("User stats response carries no schema");
            return [];
        }

        using MemoryStream stream = new(schema);

        KeyValue root = new();

        if (!root.TryReadAsBinary(stream))
        {
            logger?.Debug("Could not read the stats schema as binary KeyValues");
            return [];
        }

        // The blob is rooted at the app id; some responses nest the payload one
        // level deeper, so fall back to the first child holding a stats node.
        if (root["stats"] == KeyValue.Invalid)
        {
            KeyValue? nested = root.Children
                .FirstOrDefault(child => child["stats"] != KeyValue.Invalid);

            if (nested is not null)
            {
                root = nested;
            }
            else
            {
                logger?.Debug(
                    "Stats schema has no 'stats' node; root '{Root}' holds [{Children}]",
                    root.Name,
                    string.Join(", ", root.Children.Select(child => child.Name)));
                return [];
            }
        }

        // achievement_blocks[i].unlock_time[bit] = unlock timestamp, 0 = locked.
        Dictionary<uint, List<uint>> unlocks = [];

        foreach (CMsgClientGetUserStatsResponse.Achievement_Blocks block in response.achievement_blocks)
        {
            unlocks[block.achievement_id] = block.unlock_time;
        }

        List<AchievementInfo> achievements = [];
        int statIndex = -1;

        foreach (KeyValue stat in root["stats"].Children)
        {
            statIndex++;
            KeyValue bits = stat["bits"];

            // A stat carrying bits is an achievement bitfield. Games don't all
            // declare type 4 on it, so the bits themselves are the signal.
            if (bits == KeyValue.Invalid || bits.Children.Count == 0)
            {
                continue;
            }

            // Stat id keys the unlock blocks; it is normally the child's own
            // name, with the declared id then the position as fallbacks.
            uint statId =
                uint.TryParse(stat.Name, out uint namedId) ? namedId
                : stat["id"] != KeyValue.Invalid ? (uint)stat["id"].AsInteger()
                : (uint)statIndex;

            int bitOrdinal = -1;

            foreach (KeyValue bit in bits.Children)
            {
                bitOrdinal++;
                int bitIndex = int.TryParse(bit.Name, out int namedBit) ? namedBit : bitOrdinal;

                string? apiName = bit["name"].AsString();

                if (string.IsNullOrWhiteSpace(apiName))
                {
                    continue;
                }

                KeyValue display = bit["display"];

                long? unlockedAt =
                    unlocks.TryGetValue(statId, out List<uint>? times)
                    && bitIndex < times.Count
                    && times[bitIndex] != 0
                        ? times[bitIndex]
                        : null;

                achievements.Add(new AchievementInfo(
                    apiName,
                    Localized(display["name"]) ?? apiName,
                    Localized(display["desc"]),
                    display["icon"].AsString(),
                    display["icon_gray"].AsString(),
                    display["hidden"].AsInteger() != 0,
                    unlockedAt is not null,
                    unlockedAt,
                    null));
            }
        }

        logger?.Debug(
            "Parsed {Count} achievements from {StatCount} stats ({Unlocked} unlocked)",
            achievements.Count,
            root["stats"].Children.Count,
            achievements.Count(achievement => achievement.Unlocked));

        if (achievements.Count == 0 && root["stats"].Children.Count > 0)
        {
            logger?.Debug("Stats schema sample: {Sample}", Describe(root["stats"], 0));
        }

        return achievements;
    }

    /// <summary>
    /// Bounded text dump of a schema subtree, for when a game's layout doesn't
    /// match what the parser expects. Depth and breadth are clamped so a 700 KB
    /// schema can't flood the log.
    /// </summary>
    private static string Describe(KeyValue node, int depth)
    {
        const int MaxDepth = 5;
        const int MaxChildren = 2;

        string indent = new(' ', depth * 2);
        string name = node.Name ?? "?";

        if (node.Children.Count == 0)
        {
            return $"{indent}{name} = \"{Truncate(node.Value)}\"";
        }

        if (depth >= MaxDepth)
        {
            return $"{indent}{name} {{ …{node.Children.Count} children }}";
        }

        IEnumerable<string> lines = node.Children
            .Take(MaxChildren)
            .Select(child => Describe(child, depth + 1));

        string more = node.Children.Count > MaxChildren
            ? $"\n{indent}  …{node.Children.Count - MaxChildren} more"
            : string.Empty;

        return $"{indent}{name} {{\n{string.Join('\n', lines)}{more}\n{indent}}}";
    }

    private static string Truncate(string? value) =>
        value is { Length: > 60 } ? value[..60] + "…" : value ?? string.Empty;

    /// <summary>
    /// Schema strings are either a plain value or a per-language subtree;
    /// English wins when present, otherwise whatever the game ships first.
    /// </summary>
    private static string? Localized(KeyValue value)
    {
        if (value == KeyValue.Invalid)
        {
            return null;
        }

        if (value.Children.Count > 0)
        {
            return value["english"].AsString() ?? value.Children[0].AsString();
        }

        return value.Value;
    }
}

/// <summary>
/// Share of owners who unlocked each achievement of an app, from the keyless
/// GetGlobalAchievementPercentagesForApp endpoint. Cached in memory for 12 h —
/// these numbers move by fractions of a percent per week.
/// </summary>
public sealed class AchievementRates(IHttpClientFactory httpClientFactory, ILogger logger)
{
    private const string GlobalPercentUrl =
        "https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v2/?gameid=";

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<uint, CachedRates> _cache = new();

    /// <summary>api name → percent of owners with the achievement. Empty when unknown.</summary>
    public async Task<IReadOnlyDictionary<string, double>> GetAsync(
        uint appId,
        CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(appId, out CachedRates? cached) &&
            DateTimeOffset.UtcNow - cached.FetchedAt < CacheLifetime)
        {
            return cached.Rates;
        }

        Dictionary<string, double> rates = [];

        try
        {
            HttpClient client = httpClientFactory.CreateClient();
            RatesEnvelope? envelope = await client.GetFromJsonAsync<RatesEnvelope>(
                GlobalPercentUrl + appId, JsonOptions, cancellationToken);

            foreach (RateEntry entry in envelope?.Body?.Achievements ?? [])
            {
                if (!string.IsNullOrWhiteSpace(entry.Name))
                {
                    rates[entry.Name] = entry.Percent;
                }
            }
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Apps without global stats answer 403/400; keep whatever we had and
            // retry on the next cache miss rather than failing the whole list.
            logger.Debug(exception, "No global achievement rates for app {AppId}", appId);

            if (cached is not null)
            {
                return cached.Rates;
            }
        }

        _cache[appId] = new CachedRates(DateTimeOffset.UtcNow, rates);
        return rates;
    }

    private sealed record CachedRates(DateTimeOffset FetchedAt, IReadOnlyDictionary<string, double> Rates);

    private sealed record RatesEnvelope(
        [property: JsonPropertyName("achievementpercentages")] RatesBody? Body);

    private sealed record RatesBody(
        [property: JsonPropertyName("achievements")] List<RateEntry>? Achievements);

    private sealed record RateEntry(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("percent")] double Percent);
}
