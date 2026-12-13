using System.Globalization;
using Presence.Notifications;
using StoreItem = SteamKit2.Internal.StoreItem;
using StoreItemsResponse = SteamKit2.Internal.CStoreBrowse_GetItems_Response;

namespace Presence.Steam.Insights;

/// <summary>A wishlisted game as the store sells it to this account right now; prices are formatted in its currency.</summary>
internal sealed record WishlistGame(
    uint AppId,
    string Name,
    int DiscountPercent,
    string? FinalPrice,
    string? OriginalPrice)
{
    public bool IsFree => DiscountPercent >= WishlistSales.FreePercent;
}

/// <summary>The last wishlist read of one account: its size and the games on sale, deepest discount first.</summary>
internal sealed record WishlistReport(int WishlistCount, IReadOnlyList<WishlistGame> OnSale, DateTimeOffset ReadAt);

/// <summary>A wishlist alert: one Discord embed and in-app notification per account per sweep.</summary>
internal sealed record WishlistAlert(
    string Title,
    string Description,
    uint Color,
    IReadOnlyList<(string Name, string Value)> Fields,
    string Url);

/// <summary>Store prices of wishlisted games, and which discounts are new since the previous sweep.</summary>
internal static class WishlistSales
{
    public const int FreePercent = 100;

    /// <summary>Discord shows at most 25 fields; a short list reads better anyway.</summary>
    public const int MaxAlertFields = 10;

    private const uint ResultOk = 1;

    private const int MaxNamedGames = 3;

    /// <summary>The sold games of a store answer; free-to-play titles and unknown items are left out.</summary>
    public static IReadOnlyList<WishlistGame> GamesOf(StoreItemsResponse response) =>
        [.. response.store_items
            .Where(item => item.success == ResultOk && !item.is_free && item.best_purchase_option is not null)
            .Select(GameOf)];

    /// <summary>
    /// The games whose discount is deeper than at the previous sweep: a new
    /// sale, or a sale that went deeper. Null <paramref name="previous"/> is
    /// the account's first sweep: only the baseline, no alert.
    /// </summary>
    public static IReadOnlyList<WishlistGame> NewDiscounts(
        IReadOnlyDictionary<uint, int>? previous,
        IReadOnlyList<WishlistGame> current) =>
        previous is null
            ? []
            : [.. current.Where(game => game.DiscountPercent > previous.GetValueOrDefault(game.AppId))];

    /// <summary>What to remember for the next sweep: the discount of each game on sale.</summary>
    public static Dictionary<uint, int> DiscountsOf(IReadOnlyList<WishlistGame> current) =>
        current.Where(game => game.DiscountPercent > 0).ToDictionary(game => game.AppId, game => game.DiscountPercent);

    /// <summary>
    /// One alert for every new discount of the sweep: orange when a game is
    /// free (claim it before the offer ends), pink for plain sales. Null when nothing is new.
    /// </summary>
    public static WishlistAlert? AlertOf(IReadOnlyList<WishlistGame> fresh, ulong steamId)
    {
        if (fresh.Count == 0)
        {
            return null;
        }

        List<WishlistGame> free = [.. fresh.Where(game => game.IsFree)];
        IReadOnlyList<(string Name, string Value)> fields =
            [.. fresh.OrderByDescending(game => game.DiscountPercent).Take(MaxAlertFields).Select(FieldOf)];
        string url = fresh.Count == 1
            ? StoreUrl(fresh[0].AppId)
            : $"https://store.steampowered.com/wishlist/profiles/{steamId}/";

        return free.Count > 0
            ? new WishlistAlert(
                free.Count == 1 ? "Free on your wishlist" : $"{free.Count} wishlisted games free",
                $"{Names(free)} {(free.Count == 1 ? "is" : "are")} free to keep right now: claim before the offer ends.",
                DiscordNotifier.Orange,
                fields,
                url)
            : new WishlistAlert(
                fresh.Count == 1 ? "Wishlist sale" : $"{fresh.Count} wishlisted games on sale",
                $"{Names(fresh)} went on sale.",
                DiscordNotifier.Pink,
                fields,
                url);
    }

    public static string StoreUrl(uint appId) =>
        $"https://store.steampowered.com/app/{appId.ToString(CultureInfo.InvariantCulture)}/";

    private static WishlistGame GameOf(StoreItem item)
    {
        StoreItem.PurchaseOption price = item.best_purchase_option;
        bool freeNow = price.final_price_in_cents == 0 && price.original_price_in_cents > 0;

        return new WishlistGame(
            item.appid,
            string.IsNullOrWhiteSpace(item.name) ? $"App {item.appid}" : item.name,
            freeNow ? FreePercent : Math.Clamp(price.discount_pct, 0, FreePercent),
            EmptyAsNull(price.formatted_final_price),
            EmptyAsNull(price.formatted_original_price));
    }

    private static (string Name, string Value) FieldOf(WishlistGame game)
    {
        string was = game.OriginalPrice is { } original ? $" ~~{original}~~" : string.Empty;
        string now = game.IsFree ? "Free" : $"−{game.DiscountPercent} % · {game.FinalPrice ?? "?"}";
        return (game.Name, $"[{now}{was}]({StoreUrl(game.AppId)})");
    }

    private static string Names(IReadOnlyList<WishlistGame> games)
    {
        List<string> names = [.. games.Take(MaxNamedGames).Select(game => $"**{game.Name}**")];
        return games.Count > MaxNamedGames
            ? $"{string.Join(", ", names)} and {games.Count - MaxNamedGames} more"
            : PresenceEmbeds.JoinNames(names);
    }

    private static string? EmptyAsNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
