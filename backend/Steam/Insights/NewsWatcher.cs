using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Presence.Accounts;
using Presence.Notifications;

namespace Presence.Steam.Insights;

/// <summary>The newest announcement of an app, for the "Updated" badges.</summary>
internal sealed record NewsHeadline(uint AppId, string Gid, string Title, DateTimeOffset Date);

/// <summary>
/// Patch notes of the games the accounts idle or played in the last two
/// weeks, from ISteamNews/GetNewsForApp (no key). One cache per app serves
/// every account. Each app is read at most every <see cref="RefreshInterval"/>
/// and at most <see cref="MaxFetchesPerTick"/> per tick, so the whole app stays
/// under 300 calls a day, far below the Web API's 100,000. A new announcement
/// of a game a running account idles notifies once, deduplicated by its gid;
/// the first read of an app only records what is there.
/// </summary>
internal sealed class NewsWatcher
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);

    /// <summary>6 calls × 48 ticks = 288 calls a day at most.</summary>
    public const int MaxFetchesPerTick = 6;

    public const int MaxCachedApps = 300;

    private const int MaxResponseBytes = 256 * 1024;

    private readonly IHttpClientFactory _http;
    private readonly ILiveAccounts _accounts;
    private readonly IAccountRepository _repository;
    private readonly LibraryPlaytime _playtime;
    private readonly JsonStateFile<Dictionary<uint, AppNews>> _file;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<uint, AppNews> _cache;

    public NewsWatcher(
        IHttpClientFactory http,
        ILiveAccounts accounts,
        IAccountRepository repository,
        LibraryPlaytime playtime,
        JsonStateFile<Dictionary<uint, AppNews>> file,
        TimeProvider clock,
        ILogger logger)
    {
        _http = http;
        _accounts = accounts;
        _repository = repository;
        _playtime = playtime;
        _file = file;
        _clock = clock;
        _logger = logger;
        _cache = file.Load();
    }

    public AppNews? Find(uint appId)
    {
        lock (_gate)
        {
            return _cache.GetValueOrDefault(appId);
        }
    }

    /// <summary>The newest item of every cached app, newest first.</summary>
    public IReadOnlyList<NewsHeadline> Headlines()
    {
        lock (_gate)
        {
            return [.. _cache.Values
                .Where(news => news.Items.Count > 0)
                .Select(news => new NewsHeadline(news.AppId, news.Items[0].Gid, news.Items[0].Title, news.Items[0].Date))
                .OrderByDescending(headline => headline.Date)];
        }
    }

    /// <summary>Reads the due apps, idled ones first, within the per-tick budget.</summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        foreach (ILiveAccount account in LiveAccounts())
        {
            await _playtime.ReadAsync(account).ConfigureAwait(false);
        }

        foreach (uint appId in DueApps(_clock.GetUtcNow()))
        {
            if (await FetchAsync(appId, cancellationToken).ConfigureAwait(false) is { } items)
            {
                Store(appId, items);
            }
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Timer loop; every decision is in TickAsync, which is tested.")]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TickInterval, _clock, cancellationToken).ConfigureAwait(false);
                await TickAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private IEnumerable<ILiveAccount> LiveAccounts() =>
        _accounts.RunningUsernames.Select(_accounts.FindLive).OfType<ILiveAccount>();

    /// <summary>
    /// Apps never read or older than the refresh interval: never-read first, then
    /// the oldest read, so every app gets its turn however many there are.
    /// </summary>
    private List<uint> DueApps(DateTimeOffset now)
    {
        IEnumerable<uint> idled = _repository.GetAll().SelectMany(account => account.ExtraAppIds.Prepend(account.AppId));
        IEnumerable<uint> targets = idled.Concat(_playtime.RecentlyPlayedAppIds()).Where(appId => appId != 0).Distinct();

        lock (_gate)
        {
            return [.. targets
                .Select(appId => (AppId: appId, FetchedAt: _cache.GetValueOrDefault(appId)?.FetchedAt ?? DateTimeOffset.MinValue))
                .Where(target => now - target.FetchedAt >= RefreshInterval)
                .OrderBy(target => target.FetchedAt)
                .Select(target => target.AppId)
                .Take(MaxFetchesPerTick)];
        }
    }

    private async Task<IReadOnlyList<NewsItem>?> FetchAsync(uint appId, CancellationToken cancellationToken)
    {
        try
        {
            using HttpClient client = _http.CreateClient();
            client.MaxResponseContentBufferSize = MaxResponseBytes;
            return SteamNews.Parse(await client.GetStringAsync(SteamNews.UrlOf(appId), cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.Debug(exception, "News of app {AppId} unavailable", appId);
            return null;
        }
    }

    private void Store(uint appId, IReadOnlyList<NewsItem> items)
    {
        List<NewsItem> fresh;

        lock (_gate)
        {
            AppNews? previous = _cache.GetValueOrDefault(appId);
            // Posted after the last read too: an app read again after weeks must not announce old patches.
            fresh = previous is null
                ? []
                : [.. items.Where(item => item.Date > previous.FetchedAt && previous.Items.All(known => known.Gid != item.Gid))];
            _cache[appId] = new AppNews(appId, _clock.GetUtcNow(), items);

            foreach (uint stale in _cache.Values.OrderBy(news => news.FetchedAt).Take(_cache.Count - MaxCachedApps).Select(news => news.AppId).ToList())
            {
                _cache.Remove(stale);
            }

            _file.Save(_cache);
        }

        if (fresh.Count > 0 && LiveAccounts().FirstOrDefault(account => account.IdledAppIds.Contains(appId)) is { } idler)
        {
            foreach (NewsItem item in fresh)
            {
                Notify(idler, appId, item);
            }
        }
    }

    /// <summary>One notification per new announcement, on the first running account that idles the game.</summary>
    private static void Notify(ILiveAccount account, uint appId, NewsItem item)
    {
        string game = account.NameOf(appId);
        account.AddEvent("info", $"{game} posted news — {item.Title}");
        account.Notify(
            $"{game} updated",
            $"**{item.Title}**",
            DiscordNotifier.Pink,
            titleUrl: item.Url ?? WishlistSales.StoreUrl(appId));
    }
}
