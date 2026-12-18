using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Presence.Notifications;

namespace Presence.Steam;

/// <summary>
/// A game or DLC Steam is currently giving away or that turned free-to-play.
/// <paramref name="PermanentlyFree"/> tells a plain F2P title from a limited
/// "free to keep" promotion — the latter is worth claiming today.
/// <paramref name="PackageId"/> is the free package (sub) the store's "Add to
/// account" button grants; null when appdetails listed none (and in caches
/// written before it was captured). <paramref name="BaseAppId"/> and
/// <paramref name="BaseName"/> name the game a DLC needs: Steam refuses the DLC
/// to an account without it. Null for a game (and in older caches).
/// </summary>
internal sealed record FreeGame(
    uint AppId,
    string Name,
    bool PermanentlyFree,
    string FirstSeen,
    uint? PackageId = null,
    uint? BaseAppId = null,
    string? BaseName = null);

/// <summary>
/// Watches Steam for games that cost nothing right now.
///
/// Valve publishes no "went free" feed, so this polls the store's own search
/// endpoint (price filter "free", specials only) and confirms every candidate
/// against appdetails — a 100 % discount or an <c>is_free</c> flag. Results are
/// cached on disk and refreshed a few times a day; the store rate-limits hard,
/// so candidates are confirmed one at a time with a pause in between. While an
/// account is logged on, the sweep runs over its Steam connection instead
/// (<see cref="StoreFreeFeed"/>) and the web is only the fallback.
///
/// Claiming is a separate step: a worker asks Steam for the free license
/// (see <see cref="SteamPresenceWorker.RequestFreeLicensesAsync"/>). The client
/// session refuses free-to-keep promotions, so their free package id is kept
/// here for the store-side claim. With <see cref="AutoClaim"/> on, every sweep
/// hands the whole list to <see cref="ClaimHandler"/>.
/// </summary>
internal sealed partial class FreeGamesWatcher(
    IHttpClientFactory httpClientFactory,
    string cachePath,
    DiscordNotifier notifier,
    TimeProvider clock,
    ILogger logger,
    bool autoClaimDefault = false)
{
    /// <summary>Auto-claim state, kept next to the cache so a restart honours it.</summary>
    private sealed record WatcherSettings(bool AutoClaim);

    /// <summary>
    /// Store search, JSON envelope with a rendered result list inside. No
    /// category filter: free-to-keep DLC is wanted too, even without the base game.
    /// </summary>
    private const string SearchUrl =
        "https://store.steampowered.com/search/results/"
        + "?query&start=0&count=50&dynamic_data=&sort_by=_ASC"
        + "&maxprice=free&specials=1&infinite=1";

    /// <summary>appdetails types worth listing; soundtracks, demos and videos are not.</summary>
    private static readonly string[] ListedTypes = ["game", "dlc"];

    // No filter: the free package sits in package_groups, outside "basic".
    private const string AppDetailsUrl = "https://store.steampowered.com/api/appdetails?appids=";

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(2);

    /// <summary>The store answers 429 well before this; it is a safety net, not a target.</summary>
    private const int MaxCandidates = 40;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Lock _gate = new();
    private readonly string _settingsPath =
        Path.Combine(
            Path.GetDirectoryName(cachePath) ?? ".",
            Path.GetFileNameWithoutExtension(cachePath) + "-settings.json");

    private List<FreeGame> _games = [];
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private bool _autoClaim = autoClaimDefault;

    public IReadOnlyList<FreeGame> Current
    {
        get
        {
            lock (_gate)
            {
                return _games.ToList();
            }
        }
    }

    public DateTimeOffset? LastRefresh => _lastRefresh == DateTimeOffset.MinValue ? null : _lastRefresh;

    /// <summary>
    /// When true, every newly-spotted free game is claimed on all running
    /// accounts as soon as the sweep finds it. Wired up in <c>Program</c>; the
    /// watcher itself knows nothing about accounts.
    /// </summary>
    public bool AutoClaim
    {
        get
        {
            lock (_gate)
            {
                return _autoClaim;
            }
        }
    }

    /// <summary>
    /// Called after every sweep with the whole list, when <see cref="AutoClaim"/>
    /// is on, so a claim that failed last time is retried; a package the account
    /// already holds is skipped without asking the store. Null until <c>Program</c> sets it.
    /// </summary>
    public Func<IReadOnlyList<FreeGame>, CancellationToken, Task>? ClaimHandler { get; set; }

    public void SetAutoClaim(bool enabled)
    {
        lock (_gate)
        {
            if (_autoClaim == enabled)
            {
                return;
            }

            _autoClaim = enabled;
        }

        SaveSettings(enabled);
        logger.Information("Free-games auto-claim {State}", enabled ? "enabled" : "disabled");
    }

    /// <summary>Refreshes on start, then every few hours, until the app stops.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        LoadSettings();
        LoadFromDisk();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (clock.GetUtcNow() - _lastRefresh >= RefreshInterval)
                {
                    await RefreshAsync(cancellationToken).ConfigureAwait(false);
                }

                await Task.Delay(TimeSpan.FromMinutes(30), clock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>
    /// A logged-on account's store session, when one is up: the sweep then
    /// confirms over the Steam connection instead of one appdetails call per
    /// game. Null until <c>Program</c> sets it; no session falls back to the web.
    /// </summary>
    public Func<IStoreSession?>? StoreSource { get; set; }

    public async Task<IReadOnlyList<FreeGame>> RefreshAsync(CancellationToken cancellationToken)
    {
        if (StoreSource?.Invoke() is { } store)
        {
            return await RefreshOverSteamAsync(store, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            using HttpClient client = httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");

            IReadOnlyList<uint> candidates = await SearchAsync(client, cancellationToken).ConfigureAwait(false);
            List<FreeGame> confirmed = [];

            foreach (uint appId in candidates)
            {
                if (await ConfirmAsync(appId, client, cancellationToken).ConfigureAwait(false) is { } game)
                {
                    confirmed.Add(game);
                }

                await Task.Delay(ConfirmDelay, clock, cancellationToken).ConfigureAwait(false);
            }

            return await PublishAndClaimAsync(confirmed, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.Warning(exception, "Free-games sweep failed; keeping the previous list");
            return Current;
        }
    }

    /// <summary>
    /// The sweep over the Steam connection: the store's free items plus the web
    /// search's candidates, which may fail on its own without losing the rest.
    /// </summary>
    private async Task<IReadOnlyList<FreeGame>> RefreshOverSteamAsync(IStoreSession store, CancellationToken cancellationToken)
    {
        IReadOnlyList<uint> candidates = [];

        try
        {
            using HttpClient client = httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
            candidates = await SearchAsync(client, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.Warning(exception, "Store search failed; sweeping over the Steam connection only");
        }

        if (await StoreFreeFeed.SweepAsync(store, candidates, clock.GetUtcNow()).ConfigureAwait(false) is not { } found)
        {
            logger.Warning("Steam answered no store call; keeping the previous free-games list");
            return Current;
        }

        logger.Information("Free-games sweep over the Steam connection: {Count} free game(s)", found.Count);
        return await PublishAndClaimAsync(found, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds games found between sweeps (PICS) to the list, once per app id, and
    /// hands the list to the auto-claim; the next sweep keeps them only while still free.
    /// </summary>
    public async Task AddFoundAsync(IReadOnlyList<FreeGame> found, CancellationToken cancellationToken)
    {
        IReadOnlyList<FreeGame> current = Current;
        HashSet<uint> listed = [.. current.Select(game => game.AppId)];
        FreeGame[] added = [.. found.Where(game => !listed.Contains(game.AppId)).DistinctBy(game => game.AppId)];

        if (added.Length > 0)
        {
            await PublishAndClaimAsync([.. current, .. added], cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<uint>> SearchAsync(HttpClient client, CancellationToken cancellationToken)
    {
        string body = await client.GetStringAsync(new Uri(SearchUrl), cancellationToken).ConfigureAwait(false);
        var candidates = ParseCandidates(body).Take(MaxCandidates).ToList();

        logger.Information("Free-games sweep: {Count} candidate(s) from the store search", candidates.Count);
        return candidates;
    }

    private async Task<IReadOnlyList<FreeGame>> PublishAndClaimAsync(IReadOnlyList<FreeGame> confirmed, CancellationToken cancellationToken)
    {
        Publish(confirmed);

        if (confirmed.Count > 0 && AutoClaim && ClaimHandler is { } claim)
        {
            try
            {
                await claim(Current, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.Warning(exception, "Auto-claim of the free games failed");
            }
        }

        // The merged list: a game already known keeps its first-seen date.
        return Current;
    }

    /// <summary>
    /// App ids out of the search response. The endpoint wraps rendered rows in
    /// JSON, and each row carries its app id in a data attribute.
    /// </summary>
    public static IReadOnlyList<uint> ParseCandidates(string searchResponse)
    {
        string html = searchResponse;

        try
        {
            using var document = JsonDocument.Parse(searchResponse);

            if (document.RootElement.TryGetProperty("results_html", out JsonElement results))
            {
                html = results.GetString() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
            // Already HTML (or something else entirely) — scan it as-is.
        }

        List<uint> appIds = [];

        foreach (Match match in AppIdPattern().Matches(html))
        {
            if (uint.TryParse(match.Groups[1].Value, out uint appId)
                && appId > 0
                && !appIds.Contains(appId))
            {
                appIds.Add(appId);
            }
        }

        return appIds;
    }

    /// <summary>
    /// Checks the price with appdetails: free-to-play titles say so, and a
    /// giveaway shows a 100 % discount. Anything else is a search artefact.
    /// </summary>
    private async Task<FreeGame?> ConfirmAsync(
        uint appId,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        try
        {
            using Stream stream = await client.GetStreamAsync(new Uri(AppDetailsUrl + appId), cancellationToken).ConfigureAwait(false);
            using JsonDocument document =
                await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            return ParseAppDetails(appId, document.RootElement, clock.GetUtcNow());
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.Debug(exception, "Could not confirm app {AppId} is free", appId);
            return null;
        }
    }

    /// <summary>
    /// One appdetails answer to a free game or DLC, or null when it is neither
    /// or costs money: free-to-play titles say so, a giveaway shows a 100 % discount.
    /// </summary>
    public static FreeGame? ParseAppDetails(uint appId, JsonElement root, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(appId.ToString(), out JsonElement entry)
            || entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("data", out JsonElement data)
            || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (data.TryGetProperty("type", out JsonElement type) && !ListedTypes.Contains(type.ToString()))
        {
            return null;
        }

        string name = data.TryGetProperty("name", out JsonElement nameElement)
            && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString() ?? $"App {appId}"
                : $"App {appId}";

        bool isFreeFlag =
            data.TryGetProperty("is_free", out JsonElement isFree) && isFree.ValueKind == JsonValueKind.True;

        bool fullDiscount =
            data.TryGetProperty("price_overview", out JsonElement price)
            && price.ValueKind == JsonValueKind.Object
            && price.TryGetProperty("discount_percent", out JsonElement discount)
            && discount.ValueKind == JsonValueKind.Number
            && discount.TryGetInt32(out int percent)
            && percent == 100;

        // Steam also sets is_free during a 100 % promotion; the discount marks it as limited.
        bool permanentlyFree = isFreeFlag && !fullDiscount;

        if (!isFreeFlag && !fullDiscount)
        {
            return null;
        }

        (uint? baseAppId, string? baseName) = FindBaseGame(data);
        return new FreeGame(appId, name, permanentlyFree, now.ToString("O"), FindFreePackage(data), baseAppId, baseName);
    }

    /// <summary>
    /// The game a DLC needs, from appdetails' <c>fullgame</c>:
    /// <c>{"appid": "239140", "name": "Dying Light"}</c>; the id comes as a string,
    /// a number is read too. Nulls when the app is not a DLC.
    /// </summary>
    private static (uint? AppId, string? Name) FindBaseGame(JsonElement data)
    {
        if (!data.TryGetProperty("fullgame", out JsonElement fullGame)
            || fullGame.ValueKind != JsonValueKind.Object
            || !fullGame.TryGetProperty("appid", out JsonElement id))
        {
            return (null, null);
        }

        uint? appId = id.ValueKind switch
        {
            JsonValueKind.Number when id.TryGetUInt32(out uint number) => number,
            JsonValueKind.String when uint.TryParse(
                id.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out uint text) => text,
            _ => null,
        };

        if (appId is not > 0)
        {
            return (null, null);
        }

        string? name = fullGame.TryGetProperty("name", out JsonElement nameElement)
            && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString()
                : null;

        return (appId, string.IsNullOrWhiteSpace(name) ? null : name);
    }

    /// <summary>
    /// The package the store sells for nothing right now — what its "Add to
    /// account" button grants. Null when no package of the app is at 0.
    /// </summary>
    private static uint? FindFreePackage(JsonElement data)
    {
        if (!data.TryGetProperty("package_groups", out JsonElement groups)
            || groups.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || !group.TryGetProperty("subs", out JsonElement subs)
                || subs.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement sub in subs.EnumerateArray())
            {
                if (sub.ValueKind == JsonValueKind.Object
                    && sub.TryGetProperty("packageid", out JsonElement id)
                    && id.ValueKind == JsonValueKind.Number
                    && id.TryGetUInt32(out uint packageId)
                    && packageId > 0
                    && sub.TryGetProperty("price_in_cents_with_discount", out JsonElement cents)
                    && cents.ValueKind == JsonValueKind.Number
                    && cents.TryGetInt64(out long price)
                    && price == 0)
                {
                    return packageId;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Swaps in the new list, keeping the date each game was first seen, and
    /// announces what wasn't there before.
    /// </summary>
    private void Publish(IReadOnlyList<FreeGame> found)
    {
        List<FreeGame> fresh;
        List<FreeGame> merged;

        lock (_gate)
        {
            var known = _games.ToDictionary(game => game.AppId);

            merged = found
                .Select(game => known.TryGetValue(game.AppId, out FreeGame? seen)
                    ? game with { FirstSeen = seen.FirstSeen }
                    : game)
                .ToList();

            fresh = merged.Where(game => !known.ContainsKey(game.AppId)).ToList();
            _games = merged;
            _lastRefresh = clock.GetUtcNow();
        }

        SaveToDisk(merged);

        if (fresh.Count == 0)
        {
            return;
        }

        logger.Information("{Count} game(s) newly free", fresh.Count);

        notifier.NotifyBatch([.. fresh.Take(10).Select(PresenceEmbeds.NewFreeGame)]);
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return;
            }

            WatcherSettings? settings =
                JsonSerializer.Deserialize<WatcherSettings>(File.ReadAllText(_settingsPath), JsonOptions);

            if (settings is not null)
            {
                lock (_gate)
                {
                    _autoClaim = settings.AutoClaim;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            logger.Warning(exception, "Could not read the free-games settings");
        }
    }

    private void SaveSettings(bool autoClaim)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_settingsPath)) ?? ".");
            AtomicFile.Write(
                _settingsPath,
                JsonSerializer.SerializeToUtf8Bytes(new WatcherSettings(autoClaim), JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Warning(exception, "Could not write the free-games settings");
        }
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(cachePath))
            {
                return;
            }

            List<FreeGame>? cached =
                JsonSerializer.Deserialize<List<FreeGame>>(File.ReadAllText(cachePath), JsonOptions);

            if (cached is { Count: > 0 })
            {
                lock (_gate)
                {
                    _games = cached;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            logger.Warning(exception, "Could not read the free-games cache");
        }
    }

    private void SaveToDisk(IReadOnlyList<FreeGame> games)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath)) ?? ".");
            AtomicFile.Write(cachePath, JsonSerializer.SerializeToUtf8Bytes(games, JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Warning(exception, "Could not write the free-games cache");
        }
    }

    [GeneratedRegex(@"data-ds-appid=""(\d+)""")]
    private static partial Regex AppIdPattern();
}
