using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// The free-games sweep over a logged-on account's Steam connection: the
/// store's own "free items" query, plus the web search's candidates checked
/// with <c>StoreBrowse.GetItems</c> instead of one appdetails call each. A
/// store item tells a giveaway apart by <c>is_free_temporarily</c> or a 100 %
/// discount on its best purchase option. Whether the free-items query lists
/// 100 %-off promotions is not documented, so both sources are combined and
/// deduplicated by app id.
/// </summary>
internal static class StoreFreeFeed
{
    public const int PageSize = 50;
    public const int MaxPages = 2;
    public const int MaxCandidates = 40;
    public const int ItemsPerCall = 50;

    private const uint SteamOk = 1;
    private const int FullDiscount = 100;

    /// <summary>
    /// Free games and DLC: the giveaways of the free-items query (its plain
    /// free-to-play titles would bury them) and every confirmed search
    /// candidate. At most <see cref="MaxPages"/> query pages and one items call
    /// per <see cref="ItemsPerCall"/> candidates, plus one for the base games'
    /// names. Null when Steam answered none of the calls.
    /// </summary>
    public static async Task<IReadOnlyList<FreeGame>?> SweepAsync(
        IStoreSession store,
        IReadOnlyList<uint> searchCandidates,
        DateTimeOffset now)
    {
        List<StoreItem>? queried = await QueryAsync(store).ConfigureAwait(false);
        HashSet<uint> seen = [.. (queried ?? []).Select(item => item.appid)];
        List<StoreItem>? confirmed = await GetItemsAsync(
            store,
            [.. searchCandidates.Where(appId => appId > 0 && !seen.Contains(appId)).Distinct().Take(MaxCandidates)])
            .ConfigureAwait(false);

        if (queried is null && confirmed is null)
        {
            return null;
        }

        List<FreeGame> games =
        [
            .. Select(queried ?? [], now).Where(game => !game.PermanentlyFree),
            .. Select(confirmed ?? [], now),
        ];

        return await NameBaseGamesAsync(store, [.. games.DistinctBy(game => game.AppId)]).ConfigureAwait(false);
    }

    /// <summary>The free games and DLC among <paramref name="items"/>, one per app id.</summary>
    public static IEnumerable<FreeGame> Select(IEnumerable<StoreItem> items, DateTimeOffset now) =>
        items.Select(item => Parse(item, now)).OfType<FreeGame>().DistinctBy(game => game.AppId);

    /// <summary>
    /// A store item as a free game or DLC, or null when it is neither, failed
    /// or costs money. A temporary free flag or a 100 % discount marks a
    /// giveaway; <c>is_free</c> alone a free-to-play title.
    /// </summary>
    public static FreeGame? Parse(StoreItem item, DateTimeOffset now)
    {
        bool listed = item.type is EStoreAppType.k_EStoreAppType_Game or EStoreAppType.k_EStoreAppType_DLC;

        if (item.success != SteamOk || item.appid == 0 || !listed)
        {
            return null;
        }

        bool giveaway = item.is_free_temporarily || item.best_purchase_option?.discount_pct == FullDiscount;

        if (!giveaway && !item.is_free)
        {
            return null;
        }

        uint? baseAppId = item.type == EStoreAppType.k_EStoreAppType_DLC && item.related_items?.parent_appid > 0
            ? item.related_items.parent_appid
            : null;
        string name = string.IsNullOrWhiteSpace(item.name) ? $"App {item.appid}" : item.name;

        return new FreeGame(item.appid, name, !giveaway, now.ToString("O"), FreePackage(item), baseAppId);
    }

    /// <summary>The package sold for nothing right now: what the store's "Add to account" grants.</summary>
    public static uint? FreePackage(StoreItem item) =>
        new[] { item.best_purchase_option }
            .Concat(item.purchase_options)
            .Where(option => option is { packageid: > 0, final_price_in_cents: 0 })
            .Select(option => (uint?)(uint)option.packageid)
            .FirstOrDefault();

    private static async Task<List<StoreItem>?> QueryAsync(IStoreSession store)
    {
        List<StoreItem>? items = null;

        for (int page = 0; page < MaxPages; page++)
        {
            IReadOnlyList<StoreItem>? batch = await store.QueryFreeItemsAsync(page * PageSize, PageSize).ConfigureAwait(false);

            if (batch is null)
            {
                break;
            }

            items = [.. items ?? [], .. batch];

            if (batch.Count < PageSize)
            {
                break;
            }
        }

        return items;
    }

    private static async Task<List<StoreItem>?> GetItemsAsync(IStoreSession store, IReadOnlyList<uint> appIds)
    {
        List<StoreItem>? items = null;

        foreach (uint[] chunk in appIds.Chunk(ItemsPerCall))
        {
            if (await store.GetItemsAsync(chunk).ConfigureAwait(false) is { } batch)
            {
                items = [.. items ?? [], .. batch];
            }
        }

        return items;
    }

    /// <summary>The DLC's base-game names, from one more items call; the games stay unnamed when Steam is silent.</summary>
    private static async Task<IReadOnlyList<FreeGame>> NameBaseGamesAsync(IStoreSession store, List<FreeGame> games)
    {
        uint[] bases = [.. games.Select(game => game.BaseAppId ?? 0).Where(appId => appId > 0).Distinct().Take(ItemsPerCall)];

        if (bases.Length == 0 || await store.GetItemsAsync(bases).ConfigureAwait(false) is not { } items)
        {
            return games;
        }

        var names = items
            .Where(item => item.success == SteamOk && !string.IsNullOrWhiteSpace(item.name))
            .DistinctBy(item => item.appid)
            .ToDictionary(item => item.appid, item => item.name);

        return [.. games.Select(game => game with { BaseName = names.GetValueOrDefault(game.BaseAppId ?? 0) })];
    }
}
