using Presence.Notifications;
using Presence.Steam.Insights;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>Store answers to games on sale, the diff against the previous sweep, and the alert per threshold.</summary>
public sealed class WishlistSalesTests
{
    private const ulong SteamId = FakeLiveAccount.Self;

    [Fact]
    public void GamesOf_KeepsSoldGames_SkipsUnknownFreeToPlayAndUnpriced()
    {
        CStoreBrowse_GetItems_Response response = new();
        response.store_items.AddRange(
        [
            FakeLiveAccount.Priced(10, 50),
            new StoreItem { appid = 11, success = 2 },
            new StoreItem { appid = 12, success = 1, is_free = true, best_purchase_option = new StoreItem.PurchaseOption() },
            new StoreItem { appid = 13, success = 1, name = "Coming soon" },
        ]);

        WishlistGame game = Assert.Single(WishlistSales.GamesOf(response));

        Assert.Equal(new WishlistGame(10, "Game 10", 50, "4.99€", "19.99€"), game);
    }

    [Theory]
    [InlineData(0, 499, 1999, 0)]
    [InlineData(75, 499, 1999, 75)]
    [InlineData(99, 19, 1999, 99)]
    [InlineData(100, 0, 1999, 100)]
    [InlineData(0, 0, 1999, 100)]
    [InlineData(0, 0, 0, 0)]
    public void GamesOf_DiscountPercent_IsFreeOnlyWhenNothingIsLeftToPay(int percent, long finalCents, long originalCents, int expected)
    {
        CStoreBrowse_GetItems_Response response = new();
        response.store_items.Add(FakeLiveAccount.Priced(10, percent, finalCents, originalCents));

        WishlistGame game = Assert.Single(WishlistSales.GamesOf(response));

        Assert.Equal(expected, game.DiscountPercent);
        Assert.Equal(expected == 100, game.IsFree);
    }

    [Fact]
    public void GamesOf_NoName_FallsBackToTheAppId()
    {
        CStoreBrowse_GetItems_Response response = new();
        StoreItem item = FakeLiveAccount.Priced(10, 50);
        item.name = " ";
        response.store_items.Add(item);

        Assert.Equal("App 10", Assert.Single(WishlistSales.GamesOf(response)).Name);
    }

    [Fact]
    public void NewDiscounts_FirstSweep_IsOnlyTheBaseline() =>
        Assert.Empty(WishlistSales.NewDiscounts(null, [Game(1, 50)]));

    [Theory]
    [InlineData(0, 50, true)]
    [InlineData(25, 50, true)]
    [InlineData(50, 50, false)]
    [InlineData(75, 50, false)]
    [InlineData(50, 0, false)]
    public void NewDiscounts_AlertsOnlyOnANewOrDeeperDiscount(int previous, int current, bool expected)
    {
        Dictionary<uint, int> before = previous > 0 ? new() { [1] = previous } : [];

        Assert.Equal(expected, WishlistSales.NewDiscounts(before, [Game(1, current)]).Count == 1);
    }

    [Fact]
    public void DiscountsOf_RemembersOnlyGamesOnSale() =>
        Assert.Equal(new Dictionary<uint, int> { [1] = 50 }, WishlistSales.DiscountsOf([Game(1, 50), Game(2, 0)]));

    [Fact]
    public void AlertOf_NothingNew_IsNull() => Assert.Null(WishlistSales.AlertOf([], SteamId));

    [Fact]
    public void AlertOf_OneSale_IsAPinkAlertLinkingTheStorePage()
    {
        WishlistAlert alert = WishlistSales.AlertOf([Game(10, 75)], SteamId) ?? throw new InvalidOperationException("no alert");

        Assert.Equal("Wishlist sale", alert.Title);
        Assert.Equal("**Game 10** went on sale.", alert.Description);
        Assert.Equal(DiscordNotifier.Pink, alert.Color);
        Assert.Equal("https://store.steampowered.com/app/10/", alert.Url);
        Assert.Equal([("Game 10", "[−75 % · 4.99€ ~~19.99€~~](https://store.steampowered.com/app/10/)")], alert.Fields);
    }

    [Fact]
    public void AlertOf_AFreeGame_IsAStrongerOrangeAlertListedFirst()
    {
        WishlistAlert alert = WishlistSales.AlertOf([Game(10, 50), Game(11, 100)], SteamId)
            ?? throw new InvalidOperationException("no alert");

        Assert.Equal("Free on your wishlist", alert.Title);
        Assert.Equal("**Game 11** is free to keep right now: claim before the offer ends.", alert.Description);
        Assert.Equal(DiscordNotifier.Orange, alert.Color);
        Assert.Equal($"https://store.steampowered.com/wishlist/profiles/{SteamId}/", alert.Url);
        Assert.Equal(["Game 11", "Game 10"], alert.Fields.Select(field => field.Name));
        Assert.StartsWith("[Free ~~19.99€~~]", alert.Fields[0].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void AlertOf_ManyGames_NamesThreeAndCapsTheFields()
    {
        List<WishlistGame> games = [.. Enumerable.Range(1, 12).Select(appId => Game((uint)appId, 10 + appId))];

        WishlistAlert alert = WishlistSales.AlertOf(games, SteamId) ?? throw new InvalidOperationException("no alert");

        Assert.Equal("12 wishlisted games on sale", alert.Title);
        Assert.Equal("**Game 1**, **Game 2**, **Game 3** and 9 more went on sale.", alert.Description);
        Assert.Equal(WishlistSales.MaxAlertFields, alert.Fields.Count);
        Assert.Equal("Game 12", alert.Fields[0].Name);
    }

    [Fact]
    public void AlertOf_TwoFreeGames_SaysTheyAreFree()
    {
        WishlistAlert alert = WishlistSales.AlertOf([Game(1, 100), Game(2, 100)], SteamId)
            ?? throw new InvalidOperationException("no alert");

        Assert.Equal("2 wishlisted games free", alert.Title);
        Assert.Equal("**Game 1** and **Game 2** are free to keep right now: claim before the offer ends.", alert.Description);
    }

    private static WishlistGame Game(uint appId, int percent) =>
        new(appId, $"Game {appId}", percent, percent >= 100 ? "0.00€" : "4.99€", "19.99€");
}
