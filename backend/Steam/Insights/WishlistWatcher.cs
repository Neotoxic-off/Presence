using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Presence.Accounts;

namespace Presence.Steam.Insights;

/// <summary>
/// Reads each running account's wishlist every few hours (Steam Web API, no
/// key) and its prices over the account's own CM session, so they are in its
/// region. A discount that is new or deeper since the previous sweep sends one
/// alert per account; the discounts are persisted, so a restart does not alert again.
/// </summary>
internal sealed class WishlistWatcher
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan SweepInterval = TimeSpan.FromHours(4);

    /// <summary>Accounts swept per tick: the store is asked a few times at most each half hour.</summary>
    public const int MaxAccountsPerTick = 4;

    /// <summary>shortcut: only the first 500 wishlisted games are priced; page the store reads if someone wishlists more.</summary>
    public const int MaxWishlistGames = 500;

    public const int StoreBatchSize = 100;

    private const int MaxResponseBytes = 2 * 1024 * 1024;

    private readonly IHttpClientFactory _http;
    private readonly ILiveAccounts _accounts;
    private readonly IAccountRepository _repository;
    private readonly JsonStateFile<Dictionary<string, Dictionary<uint, int>>> _file;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Dictionary<uint, int>> _discounts;
    private readonly ConcurrentDictionary<string, WishlistReport> _reports = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastAttempt = new(StringComparer.OrdinalIgnoreCase);

    public WishlistWatcher(
        IHttpClientFactory http,
        ILiveAccounts accounts,
        IAccountRepository repository,
        JsonStateFile<Dictionary<string, Dictionary<uint, int>>> file,
        TimeProvider clock,
        ILogger logger)
    {
        _http = http;
        _accounts = accounts;
        _repository = repository;
        _file = file;
        _clock = clock;
        _logger = logger;
        _discounts = new(file.Load(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True when the account was swept less than a tick ago: an on-demand read must not ask Steam again.</summary>
    public bool SweptRecently(string username) =>
        _lastAttempt.TryGetValue(username, out DateTimeOffset at) && _clock.GetUtcNow() - at < TickInterval;

    /// <summary>The account's last read, null before the first one of this run.</summary>
    public WishlistReport? Report(string username) => _reports.GetValueOrDefault(username);

    /// <summary>Sweeps the running accounts that are due, a few per tick.</summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        List<ILiveAccount> due = [.. _accounts.RunningUsernames
            .Where(username => !_lastAttempt.TryGetValue(username, out DateTimeOffset at) || now - at >= SweepInterval)
            .Select(_accounts.FindLive)
            .OfType<ILiveAccount>()
            .Take(MaxAccountsPerTick)];

        foreach (ILiveAccount account in due)
        {
            await SweepAsync(account, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads the wishlist and its prices, alerts on new discounts; null when Steam did not answer.</summary>
    public async Task<WishlistReport?> SweepAsync(ILiveAccount account, CancellationToken cancellationToken)
    {
        _lastAttempt[account.Username] = _clock.GetUtcNow();

        if (await ReadWishlistAsync(account.SteamId, cancellationToken).ConfigureAwait(false) is not { } appIds)
        {
            return null;
        }

        List<WishlistGame> games = [];

        foreach (uint[] batch in appIds.Chunk(StoreBatchSize))
        {
            if (await account.GetStoreItemsAsync(batch).ConfigureAwait(false) is not { } items)
            {
                _logger.Debug("{Account}: the store did not price the wishlist", account.Username);
                return null;
            }

            games.AddRange(WishlistSales.GamesOf(items));
        }

        WishlistReport report = new(
            appIds.Count,
            [.. games.Where(game => game.DiscountPercent > 0).OrderByDescending(game => game.DiscountPercent).ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)],
            _clock.GetUtcNow());
        _reports[account.Username] = report;

        // An empty answer is often a blip: keeping the baseline stops the next sweep from re-alerting every running sale.
        if (appIds.Count > 0)
        {
            Alert(account, Remember(account.Username, games));
        }

        return report;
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

    /// <summary>Stores this sweep's discounts and answers the ones that are new since the previous sweep.</summary>
    private IReadOnlyList<WishlistGame> Remember(string username, IReadOnlyList<WishlistGame> games)
    {
        lock (_gate)
        {
            IReadOnlyList<WishlistGame> fresh = WishlistSales.NewDiscounts(_discounts.GetValueOrDefault(username), games);
            _discounts[username] = WishlistSales.DiscountsOf(games);
            HashSet<string> known = [.. _repository.GetAll().Select(account => account.Username)];
            foreach (string deleted in _discounts.Keys.Where(key => !known.Contains(key)).ToList())
            {
                _discounts.Remove(deleted);
            }

            _file.Save(_discounts);
            return fresh;
        }
    }

    private static void Alert(ILiveAccount account, IReadOnlyList<WishlistGame> fresh)
    {
        if (WishlistSales.AlertOf(fresh, account.SteamId) is not { } alert)
        {
            return;
        }

        account.AddEvent("info", $"{alert.Title} — {string.Join(", ", fresh.Select(game => $"{game.Name} −{game.DiscountPercent} %"))}");
        account.Notify(alert.Title, alert.Description, alert.Color, alert.Fields, alert.Url);
    }

    /// <summary>The wishlisted app ids, highest priority first; null when Steam did not answer.</summary>
    private async Task<IReadOnlyList<uint>?> ReadWishlistAsync(ulong steamId, CancellationToken cancellationToken)
    {
        Uri url = new(
            "https://api.steampowered.com/IWishlistService/GetWishlist/v1/?steamid="
            + steamId.ToString(CultureInfo.InvariantCulture));

        try
        {
            using HttpClient client = _http.CreateClient();
            client.MaxResponseContentBufferSize = MaxResponseBytes;
            string body = await client.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            return WishlistAppIds(body);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.Debug(exception, "Wishlist of {SteamId} unavailable", steamId);
            return null;
        }
    }

    /// <summary>
    /// The app ids of a GetWishlist answer, by priority. A private or empty
    /// wishlist answers without items: that is an empty list, not a failure.
    /// </summary>
    public static IReadOnlyList<uint> WishlistAppIds(string body)
    {
        using var document = JsonDocument.Parse(body);

        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("response", out JsonElement response)
            || response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("items", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. items.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object)
            .Select(item => (
                AppId: NumberOf(item, "appid") is { } appId && appId is > 0 and <= uint.MaxValue ? (uint)appId : 0,
                Priority: NumberOf(item, "priority") is { } rank && rank is >= int.MinValue and <= int.MaxValue ? (int)rank : int.MaxValue))
            .Where(item => item.AppId != 0)
            .OrderBy(item => item.Priority)
            .Select(item => item.AppId)
            .Distinct()
            .Take(MaxWishlistGames)];
    }

    /// <summary>The whole number under <paramref name="name"/>; null when missing or of another shape.</summary>
    private static long? NumberOf(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            ? number
            : null;
}
