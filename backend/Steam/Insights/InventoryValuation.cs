using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Serilog;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam.Insights;

internal sealed record InventoryReport(
    long Cards,
    long FoilCards,
    long BoosterPacks,
    long Gems,
    long Backgrounds,
    long Emoticons,
    InventoryValue? EstimatedValue,
    string FetchedAt);

/// <summary>Market value of the priced part of the inventory; <c>PricedItems</c> of <c>TotalItems</c> marketable items have a price.</summary>
internal sealed record InventoryValue(long AmountCents, string Currency, long PricedItems, long TotalItems);

/// <summary>What the community inventory holds, before prices: market hash name → number of items.</summary>
internal sealed record InventoryCounts(
    long Cards,
    long FoilCards,
    long BoosterPacks,
    long Gems,
    long Backgrounds,
    long Emoticons,
    IReadOnlyDictionary<string, long> Marketable);

/// <summary>A cached market price; null cents when the market lists none.</summary>
internal sealed record CachedPrice(long? Cents, DateTimeOffset FetchedAt);

/// <summary>
/// Trading cards, packs, gems and the rest of the Steam Community inventory,
/// with an estimate of their market value. The Steam market rate-limits hard:
/// each request prices at most <see cref="MaxNewPricesPerRequest"/> items it has
/// no fresh price for, and every price is kept for a day.
/// </summary>
internal sealed class InventoryValuation
{
    public const int MaxNewPricesPerRequest = 10;
    public const long MaxPriceResponseBytes = 16 * 1024;
    public static readonly TimeSpan InventoryLifetime = TimeSpan.FromHours(1);
    public static readonly TimeSpan PriceLifetime = TimeSpan.FromHours(24);

    // shortcut: inventories past 10 pages (20 000 items) are counted partially; page further if one shows up.
    private const int MaxPages = 10;
    private const int SackOfGemsSize = 1000;
    private const string SackOfGems = "753-Sack of Gems";

    private static readonly JsonSerializerOptions PriceJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly IHttpClientFactory _http;
    private readonly string _pricesPath;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CachedPrice> _prices;
    private readonly ConcurrentDictionary<string, (InventoryCounts Counts, DateTimeOffset FetchedAt)> _inventories =
        new(StringComparer.OrdinalIgnoreCase);

    public InventoryValuation(IHttpClientFactory http, string pricesPath, TimeProvider clock, ILogger logger)
    {
        _http = http;
        _pricesPath = pricesPath;
        _clock = clock;
        _logger = logger;
        _prices = LoadPrices();
    }

    /// <summary>The inventory (read from Steam at most once an hour), or null when Steam does not answer.</summary>
    public async Task<InventoryReport?> ReadAsync(ILiveAccount account, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock.GetUtcNow();

        if (!_inventories.TryGetValue(account.Username, out (InventoryCounts Counts, DateTimeOffset FetchedAt) inventory)
            || now - inventory.FetchedAt >= InventoryLifetime)
        {
            if (await ReadCountsAsync(account).ConfigureAwait(false) is not { } counts)
            {
                return null;
            }

            inventory = (counts, now);
            _inventories[account.Username] = inventory;
        }

        (int currencyId, string currency) = MarketCurrencyOf(account.WalletCurrency);
        await PriceMissingAsync(inventory.Counts.Marketable, currencyId, cancellationToken).ConfigureAwait(false);

        InventoryCounts held = inventory.Counts;
        return new InventoryReport(
            held.Cards,
            held.FoilCards,
            held.BoosterPacks,
            held.Gems,
            held.Backgrounds,
            held.Emoticons,
            Estimate(held.Marketable, name => FreshPrice(currencyId, name, now), currency),
            inventory.FetchedAt.ToString("O", CultureInfo.InvariantCulture));
    }

    /// <summary>Counts every item by its tags: item class, and card border for foils.</summary>
    public static InventoryCounts Classify(IEnumerable<CEcon_GetInventoryItemsWithDescriptions_Response> pages)
    {
        long cards = 0, foils = 0, boosters = 0, gems = 0, backgrounds = 0, emoticons = 0;
        Dictionary<string, long> marketable = new(StringComparer.Ordinal);

        foreach (CEcon_GetInventoryItemsWithDescriptions_Response page in pages)
        {
            Dictionary<(ulong, ulong), CEconItem_Description> descriptions = page.descriptions
                .DistinctBy(description => (description.classid, description.instanceid))
                .ToDictionary(description => (description.classid, description.instanceid));

            foreach (CEcon_Asset asset in page.assets)
            {
                if (!descriptions.TryGetValue((asset.classid, asset.instanceid), out CEconItem_Description? description))
                {
                    continue;
                }

                switch (TagOf(description, "item_class"))
                {
                    case "item_class_2" when TagOf(description, "cardborder") == "cardborder_1":
                        foils += asset.amount;
                        break;
                    case "item_class_2":
                        cards += asset.amount;
                        break;
                    case "item_class_3":
                        backgrounds += asset.amount;
                        break;
                    case "item_class_4":
                        emoticons += asset.amount;
                        break;
                    case "item_class_5":
                        boosters += asset.amount;
                        break;
                    case "item_class_7":
                        gems += description.market_hash_name == SackOfGems ? asset.amount * SackOfGemsSize : asset.amount;
                        break;
                }

                if (description.marketable && !string.IsNullOrEmpty(description.market_hash_name))
                {
                    marketable[description.market_hash_name] =
                        marketable.GetValueOrDefault(description.market_hash_name) + asset.amount;
                }
            }
        }

        return new InventoryCounts(cards, foils, boosters, gems, backgrounds, emoticons, marketable);
    }

    /// <summary>Value of the items that have a price; null when none has.</summary>
    public static InventoryValue? Estimate(
        IReadOnlyDictionary<string, long> marketable,
        Func<string, long?> priceOf,
        string currency)
    {
        long amountCents = 0;
        long priced = 0;

        foreach ((string name, long count) in marketable)
        {
            if (priceOf(name) is { } cents)
            {
                amountCents += cents * count;
                priced += count;
            }
        }

        return priced == 0 ? null : new InventoryValue(amountCents, currency, priced, marketable.Values.Sum());
    }

    /// <summary>
    /// Cents in a market price as Steam formats it for the currency ("0,05€",
    /// "$1,234.56", "1,--€", "5 pуб."): a last separator followed by one or two
    /// digits starts the decimals, any other one groups thousands.
    /// </summary>
    public static long? ParseCents(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32 || !text.Any(char.IsAsciiDigit))
        {
            return null;
        }

        // A trailing separator belongs to the currency ("pуб.") or to "--" cents, never to the number.
        string number = new string(text.Where(character => char.IsAsciiDigit(character) || character is ',' or '.').ToArray())
            .TrimEnd(',', '.');
        int separator = number.LastIndexOfAny([',', '.']);
        bool hasDecimals = separator >= 0 && number.Length - separator - 1 is 1 or 2;
        string units = new((hasDecimals ? number[..separator] : number).Where(char.IsAsciiDigit).ToArray());
        string decimals = hasDecimals ? number[(separator + 1)..].PadRight(2, '0') : "00";

        return long.TryParse(units + decimals, NumberStyles.None, CultureInfo.InvariantCulture, out long cents)
            ? cents
            : null;
    }

    /// <summary>Steam market currency id (its ECurrencyCode) of the wallet, EUR when unknown.</summary>
    public static (int Id, string Code) MarketCurrencyOf(string? walletCurrency)
    {
        ECurrencyCode code = Enum.GetValues<ECurrencyCode>()
            .FirstOrDefault(
                value => value != ECurrencyCode.Invalid && string.Equals(value.ToString(), walletCurrency, StringComparison.Ordinal),
                ECurrencyCode.EUR);

        return ((int)code, code.ToString());
    }

    private static async Task<InventoryCounts?> ReadCountsAsync(ILiveAccount account)
    {
        List<CEcon_GetInventoryItemsWithDescriptions_Response> pages = [];
        ulong start = 0;

        for (int page = 0; page < MaxPages; page++)
        {
            if (await account.GetCommunityInventoryPageAsync(start).ConfigureAwait(false) is not { } response)
            {
                return null;
            }

            pages.Add(response);

            if (!response.more_items || response.last_assetid == start)
            {
                break;
            }

            start = response.last_assetid;
        }

        return Classify(pages);
    }

    /// <summary>Prices the most held items that have no fresh price, at most <see cref="MaxNewPricesPerRequest"/>.</summary>
    private async Task PriceMissingAsync(
        IReadOnlyDictionary<string, long> marketable,
        int currencyId,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        string[] missing;

        lock (_gate)
        {
            missing = marketable
                .Where(item => !IsFresh(_prices.GetValueOrDefault(PriceKey(currencyId, item.Key)), now))
                .OrderByDescending(item => item.Value)
                .ThenBy(item => item.Key, StringComparer.Ordinal)
                .Take(MaxNewPricesPerRequest)
                .Select(item => item.Key)
                .ToArray();
        }

        if (missing.Length == 0)
        {
            return;
        }

        using HttpClient client = _http.CreateClient();
        client.MaxResponseContentBufferSize = MaxPriceResponseBytes;

        foreach (string name in missing)
        {
            if (await FetchPriceAsync(client, name, currencyId, cancellationToken).ConfigureAwait(false) is not { } price)
            {
                break; // rate-limited or unreachable: try again on the next request
            }

            lock (_gate)
            {
                _prices[PriceKey(currencyId, name)] = new CachedPrice(price.Cents, now);
            }
        }

        await SavePricesAsync().ConfigureAwait(false);
    }

    /// <summary>The market's answer (with null cents when it lists no price), or null when it did not answer.</summary>
    private async Task<CachedPrice?> FetchPriceAsync(
        HttpClient client,
        string name,
        int currencyId,
        CancellationToken cancellationToken)
    {
        Uri url = new(
            "https://steamcommunity.com/market/priceoverview/?appid=753"
            + $"&currency={currencyId}&market_hash_name={Uri.EscapeDataString(name)}");

        try
        {
            string body = await client.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            PriceOverview? overview = JsonSerializer.Deserialize<PriceOverview>(body, PriceJson);
            long? cents = overview is { Success: true } ? ParseCents(overview.LowestPrice ?? overview.MedianPrice) : null;
            return new CachedPrice(cents, _clock.GetUtcNow());
        }
        catch (HttpRequestException exception) when (exception.StatusCode is not (null or HttpStatusCode.TooManyRequests))
        {
            // The market answers an error for an item it cannot price: remember that, like a missing price.
            return new CachedPrice(null, _clock.GetUtcNow());
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.Debug(exception, "Market price of {Item} unavailable", name);
            return null;
        }
    }

    private long? FreshPrice(int currencyId, string name, DateTimeOffset now)
    {
        lock (_gate)
        {
            CachedPrice? price = _prices.GetValueOrDefault(PriceKey(currencyId, name));
            return IsFresh(price, now) ? price?.Cents : null;
        }
    }

    private static bool IsFresh(CachedPrice? price, DateTimeOffset now) =>
        price is not null && now - price.FetchedAt < PriceLifetime;

    private static string PriceKey(int currencyId, string name) =>
        $"{currencyId.ToString(CultureInfo.InvariantCulture)}/{name}";

    private Dictionary<string, CachedPrice> LoadPrices()
    {
        try
        {
            return File.Exists(_pricesPath)
                ? JsonSerializer.Deserialize<Dictionary<string, CachedPrice>>(File.ReadAllText(_pricesPath)) ?? []
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read market prices {Path}", _pricesPath);
            return [];
        }
    }

    private async Task SavePricesAsync()
    {
        byte[] json;
        DateTimeOffset now = _clock.GetUtcNow();

        lock (_gate)
        {
            // Stale prices are never read again: drop them so the file stays small.
            foreach (string stale in _prices.Where(price => !IsFresh(price.Value, now)).Select(price => price.Key).ToList())
            {
                _prices.Remove(stale);
            }

            json = JsonSerializer.SerializeToUtf8Bytes(_prices);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_pricesPath)) ?? ".");
            await AtomicFile.WriteAsync(_pricesPath, new MemoryStream(json)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write market prices {Path}", _pricesPath);
        }
    }

    private static string? TagOf(CEconItem_Description description, string category) =>
        description.tags.FirstOrDefault(tag => tag.category == category)?.internal_name;

    private sealed record PriceOverview(bool Success, string? LowestPrice, string? MedianPrice);
}
