using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Presence.Steam;

internal sealed record CatalogEntry(uint AppId, string Name);

internal sealed record CatalogPage(int Total, int Page, int PageSize, IReadOnlyList<CatalogEntry> Items);

/// <summary>
/// Browsable Steam game catalog backing the game picker.
///
/// Valve removed the keyless ISteamApps/GetAppList endpoint, so browsing uses
/// SteamSpy's "all" dump instead: popularity-ordered (most owned first), 1000
/// games per page, rate-limited to one page per minute. The first page is
/// fetched on demand; the rest tops up in the background and the whole list is
/// cached on disk for a week. Text searches bypass the dump and hit the Steam
/// store search live, so any app remains findable; numeric queries resolve as
/// a direct app id.
/// </summary>
internal sealed class SteamAppCatalog(
    IHttpClientFactory httpClientFactory,
    string cachePath,
    TimeProvider clock,
    ILogger logger) : IDisposable
{
    private const string SteamSpyPageUrl = "https://steamspy.com/api.php?request=all&page=";
    private const string StoreSearchUrl =
        "https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=";
    private const string AppDetailsUrl =
        "https://store.steampowered.com/api/appdetails?filters=basic&appids=";

    /// <summary>20 SteamSpy pages ≈ the 20k most-owned games.</summary>
    private const int MaxBrowsePages = 20;

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan SteamSpyPageDelay = TimeSpan.FromSeconds(61);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>appId → is it an actual game (not DLC/music/demo), per appdetails.</summary>
    private readonly ConcurrentDictionary<uint, bool> _isGame = new();

    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private List<CatalogEntry> _entries = [];
    private int _pagesFetched;
    private bool _loaded;
    private Task? _topUpTask;

    public void Dispose() => _loadGate.Dispose();

    public async Task<CatalogPage> SearchAsync(
        string? query,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        string trimmed = query?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

            List<CatalogEntry> snapshot;
            lock (_stateGate)
            {
                snapshot = _entries.ToList();
            }

            return new CatalogPage(
                snapshot.Count,
                page,
                pageSize,
                snapshot.Skip(page * pageSize).Take(pageSize).ToList());
        }

        if (uint.TryParse(trimmed, out uint appId) && appId > 0)
        {
            CatalogEntry? known;
            lock (_stateGate)
            {
                known = _entries.FirstOrDefault(entry => entry.AppId == appId);
            }

            return new CatalogPage(1, 0, pageSize, [known ?? new CatalogEntry(appId, trimmed)]);
        }

        IReadOnlyList<CatalogEntry> found = await StoreSearchAsync(trimmed, cancellationToken).ConfigureAwait(false);
        return new CatalogPage(found.Count, 0, pageSize, found);
    }

    private async Task<IReadOnlyList<CatalogEntry>> StoreSearchAsync(
        string term,
        CancellationToken cancellationToken)
    {
        using HttpClient client = httpClientFactory.CreateClient();
        string url = StoreSearchUrl + Uri.EscapeDataString(term);

        StoreSearchResponse? response =
            await client.GetFromJsonAsync<StoreSearchResponse>(url, JsonOptions, cancellationToken).ConfigureAwait(false);

        var candidates = (response?.Items ?? [])
            .Where(item => item.Type is null or "app")
            .Select(item => new CatalogEntry(item.Id, item.Name))
            .ToList();

        // storesearch labels DLC as plain apps; appdetails knows the real type.
        bool[] verdicts = await Task.WhenAll(
            candidates.Select(entry => IsGameAsync(entry.AppId, client, cancellationToken))).ConfigureAwait(false);

        return candidates.Where((_, index) => verdicts[index]).ToList();
    }

    private async Task<bool> IsGameAsync(uint appId, HttpClient client, CancellationToken cancellationToken)
    {
        if (_isGame.TryGetValue(appId, out bool cached))
        {
            return cached;
        }

        try
        {
            using Stream stream =
                await client.GetStreamAsync(new Uri(AppDetailsUrl + appId), cancellationToken).ConfigureAwait(false);
            using JsonDocument document =
                await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (Property(document.RootElement, appId.ToString()) is { } entry &&
                Property(entry, "data") is { } data &&
                Property(data, "type") is { ValueKind: JsonValueKind.String } type)
            {
                bool isGame = type.GetString() == "game";
                _isGame[appId] = isGame;
                return isGame;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            // fall through
        }

        // Unknown type (delisted app, appdetails down or rate-limited): keep the
        // result rather than hide it, and don't cache so a later search retries.
        return true;
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        lock (_stateGate)
        {
            if (_loaded)
            {
                StartTopUpLocked();
                return;
            }
        }

        await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                if (_loaded)
                {
                    StartTopUpLocked();
                    return;
                }
            }

            CatalogCache? cached = LoadFromDisk();

            if (cached is null)
            {
                List<CatalogEntry> firstPage = await FetchSteamSpyPageAsync(0, cancellationToken).ConfigureAwait(false);
                cached = new CatalogCache(1, firstPage);
                SaveToDisk(cached);
            }

            lock (_stateGate)
            {
                _entries = cached.Entries;
                _pagesFetched = cached.Pages;
                _loaded = true;
                StartTopUpLocked();
            }
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>Fetches the remaining SteamSpy pages, one per minute. Caller holds _stateGate.</summary>
    private void StartTopUpLocked()
    {
        if (_pagesFetched >= MaxBrowsePages || _topUpTask is { IsCompleted: false })
        {
            return;
        }

        _topUpTask = Task.Run(TopUpAsync);
    }

    private async Task TopUpAsync()
    {
        try
        {
            while (true)
            {
                int nextPage;
                lock (_stateGate)
                {
                    if (_pagesFetched >= MaxBrowsePages)
                    {
                        return;
                    }

                    nextPage = _pagesFetched;
                }

                await Task.Delay(SteamSpyPageDelay, clock).ConfigureAwait(false);

                List<CatalogEntry> pageEntries = await FetchSteamSpyPageAsync(nextPage, CancellationToken.None).ConfigureAwait(false);

                CatalogCache snapshot;
                lock (_stateGate)
                {
                    var seen = _entries.Select(entry => entry.AppId).ToHashSet();
                    _entries.AddRange(pageEntries.Where(entry => seen.Add(entry.AppId)));
                    _pagesFetched = nextPage + 1;
                    snapshot = new CatalogCache(_pagesFetched, _entries.ToList());
                }

                SaveToDisk(snapshot);

                if (pageEntries.Count == 0)
                {
                    // Ran out of pages before the cap.
                    lock (_stateGate)
                    {
                        _pagesFetched = MaxBrowsePages;
                    }

                    return;
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.Warning(exception, "Catalog top-up stopped; browse list stays partial");
        }
    }

    private async Task<List<CatalogEntry>> FetchSteamSpyPageAsync(int page, CancellationToken cancellationToken)
    {
        logger.Information("Fetching SteamSpy catalog page {Page}…", page);

        using HttpClient client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);

        using Stream stream =
            await client.GetStreamAsync(new Uri(SteamSpyPageUrl + page), cancellationToken).ConfigureAwait(false);
        using JsonDocument document =
            await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"SteamSpy page {page} is not an object");
        }

        List<CatalogEntry> entries = [];

        // Object keyed by app id; property order is SteamSpy's popularity order.
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (Property(property.Value, "appid") is not { ValueKind: JsonValueKind.Number } idElement ||
                !idElement.TryGetUInt32(out uint appId) ||
                appId == 0)
            {
                continue;
            }

            string? name = Property(property.Value, "name") is { ValueKind: JsonValueKind.String } nameElement
                ? nameElement.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(name))
            {
                entries.Add(new CatalogEntry(appId, name.Trim()));
            }
        }

        logger.Information("SteamSpy page {Page}: {Count} games", page, entries.Count);
        return entries;
    }

    private CatalogCache? LoadFromDisk()
    {
        try
        {
            FileInfo file = new(cachePath);

            if (!file.Exists || clock.GetUtcNow().UtcDateTime - file.LastWriteTimeUtc > CacheLifetime)
            {
                return null;
            }

            using FileStream stream = file.OpenRead();
            CatalogCache? cache = JsonSerializer.Deserialize<CatalogCache>(stream, JsonOptions);

            if (cache is { Entries.Count: > 0 })
            {
                logger.Information(
                    "Loaded {Count} catalog entries ({Pages} pages) from disk cache",
                    cache.Entries.Count, cache.Pages);
                return cache;
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            logger.Warning(exception, "Failed to read catalog cache; refetching");
        }

        return null;
    }

    private void SaveToDisk(CatalogCache cache)
    {
        try
        {
            string? directory = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using FileStream stream = File.Create(cachePath);
            JsonSerializer.Serialize(stream, cache, JsonOptions);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Warning(exception, "Failed to write catalog cache");
        }
    }

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
            ? value
            : null;

    private sealed record CatalogCache(int Pages, List<CatalogEntry> Entries);

    private sealed record StoreSearchItem(
        [property: JsonPropertyName("id")] uint Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("type")] string? Type);

    private sealed record StoreSearchResponse(
        [property: JsonPropertyName("items")] List<StoreSearchItem>? Items);
}
