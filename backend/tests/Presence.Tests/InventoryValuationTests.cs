using System.Net;
using Presence.Steam.Insights;
using Serilog.Core;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Inventory classification and its market estimate: the per-request pricing
/// bound, the 24 h price cache and the 1 h inventory cache.
/// </summary>
public sealed class InventoryValuationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-inventory-").FullName;
    private readonly ManualClock _clock = new();
    private readonly StubHttp _http = new(_ => StubHttp.Json("""{"success":true,"lowest_price":"0,05€"}"""));
    private readonly FakeLiveAccount _account = new();

    private string PricesPath => Path.Combine(_directory, "market-prices.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Classify_CountsEachKindAndGemsWithSacks()
    {
        InventoryCounts counts = InventoryValuation.Classify([Page(
            (Card("Card A"), 2),
            (Card("Card A (Foil)", foil: true), 1),
            (Item("Pack", "item_class_5"), 3),
            (Item("Background", "item_class_3"), 1),
            (Item("Emoticon", "item_class_4"), 4),
            (Gems(), 450),
            (Item("753-Sack of Gems", "item_class_7"), 2))]);

        Assert.Equal((2, 1, 3, 1, 4, 2450), (counts.Cards, counts.FoilCards, counts.BoosterPacks, counts.Backgrounds, counts.Emoticons, counts.Gems));
        Assert.Equal(13, counts.Marketable.Values.Sum());
        Assert.DoesNotContain("753-Gems", counts.Marketable.Keys);
    }

    [Theory]
    [InlineData("0,05€", 5L)]
    [InlineData("$1,234.56", 123456L)]
    [InlineData("1.234,5 pуб.", 123450L)]
    [InlineData("1,--€", 100L)]
    [InlineData("¥ 1,234", 123400L)]
    [InlineData("", null)]
    [InlineData("--", null)]
    [InlineData(null, null)]
    public void ParseCents_ReadsSteamFormattedPrices(string? text, long? cents) =>
        Assert.Equal(cents, InventoryValuation.ParseCents(text));

    [Theory]
    [InlineData("USD", 1, "USD")]
    [InlineData("GBP", 2, "GBP")]
    [InlineData(null, 3, "EUR")]
    [InlineData("Invalid", 3, "EUR")]
    [InlineData("XYZ", 3, "EUR")]
    public void MarketCurrencyOf_UsesTheWalletElseEuro(string? wallet, int id, string code) =>
        Assert.Equal((id, code), InventoryValuation.MarketCurrencyOf(wallet));

    [Fact]
    public void Estimate_NothingPriced_IsNull() =>
        Assert.Null(InventoryValuation.Estimate(new Dictionary<string, long> { ["A"] = 2 }, _ => null, "EUR"));

    [Fact]
    public void Estimate_SumsThePricedItemsAndCountsTheRest()
    {
        InventoryValue? value = InventoryValuation.Estimate(
            new Dictionary<string, long> { ["A"] = 2, ["B"] = 3 },
            name => name == "A" ? 7 : null,
            "EUR");

        Assert.Equal(new InventoryValue(14, "EUR", 2, 5), value);
    }

    [Fact]
    public async Task ReadAsync_PricesAtMostTenNewItemsPerRequest()
    {
        _account.InventoryPages.Add(Page(Enumerable.Range(1, 12).Select(index => (Card($"Card {index:00}"), 1L)).ToArray()));
        InventoryValuation valuation = NewValuation();

        InventoryReport? first = await valuation.ReadAsync(_account, CancellationToken.None);
        int afterFirst = _http.Requests.Count;
        InventoryReport? second = await valuation.ReadAsync(_account, CancellationToken.None);

        Assert.Equal((10, 10L, 12L), (afterFirst, first?.EstimatedValue?.PricedItems, first?.EstimatedValue?.TotalItems));
        Assert.Equal((12, 12L, 60L), (_http.Requests.Count, second?.EstimatedValue?.PricedItems, second?.EstimatedValue?.AmountCents));
    }

    [Fact]
    public async Task ReadAsync_KeepsPricesForADay()
    {
        _account.InventoryPages.AddRange([Page((Card("Card A"), 1)), Page((Card("Card A"), 1)), Page((Card("Card A"), 1))]);
        InventoryValuation valuation = NewValuation();

        await valuation.ReadAsync(_account, CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(23));
        await valuation.ReadAsync(_account, CancellationToken.None);
        int withinADay = _http.Requests.Count;
        _clock.Advance(TimeSpan.FromHours(1));
        await valuation.ReadAsync(_account, CancellationToken.None);

        Assert.Equal((1, 2), (withinADay, _http.Requests.Count));
    }

    [Fact]
    public async Task ReadAsync_PricesSurviveARestart()
    {
        _account.InventoryPages.AddRange([Page((Card("Card A"), 1)), Page((Card("Card A"), 1))]);
        await NewValuation().ReadAsync(_account, CancellationToken.None);

        InventoryReport? report = await NewValuation().ReadAsync(_account, CancellationToken.None);

        Assert.Single(_http.Requests);
        Assert.Equal(5, report?.EstimatedValue?.AmountCents);
    }

    [Fact]
    public async Task ReadAsync_ReadsTheInventoryAtMostOnceAnHour()
    {
        _account.InventoryPages.AddRange([Page((Card("Card A"), 1)), Page((Card("Card A"), 2))]);
        InventoryValuation valuation = NewValuation();

        await valuation.ReadAsync(_account, CancellationToken.None);
        InventoryReport? cached = await valuation.ReadAsync(_account, CancellationToken.None);
        _clock.Advance(InventoryValuation.InventoryLifetime);
        InventoryReport? fresh = await valuation.ReadAsync(_account, CancellationToken.None);

        Assert.Equal((1L, 2L, 2), (cached?.Cards, fresh?.Cards, _account.InventoryReads));
        Assert.Equal(_clock.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture), fresh?.FetchedAt);
    }

    [Fact]
    public async Task ReadAsync_MarketRateLimited_StopsAndRetriesNextTime()
    {
        _account.InventoryPages.Add(Page((Card("Card A"), 1), (Card("Card B"), 1)));
        _http.Respond = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        InventoryValuation valuation = NewValuation();

        InventoryReport? limited = await valuation.ReadAsync(_account, CancellationToken.None);
        await valuation.ReadAsync(_account, CancellationToken.None);

        Assert.Null(limited?.EstimatedValue);
        Assert.Equal(2, _http.Requests.Count);
    }

    [Fact]
    public async Task ReadAsync_OversizedMarketAnswer_IsNotParsed()
    {
        _account.InventoryPages.Add(Page((Card("Card A"), 1)));
        _http.Respond = _ => StubHttp.Json(new string(' ', (int)InventoryValuation.MaxPriceResponseBytes + 1));

        InventoryReport? report = await NewValuation().ReadAsync(_account, CancellationToken.None);

        Assert.Null(report?.EstimatedValue);
        Assert.Equal(1L, report?.Cards);
    }

    [Fact]
    public async Task ReadAsync_SteamSilent_ReturnsNull()
    {
        Assert.Null(await NewValuation().ReadAsync(_account, CancellationToken.None));
    }

    internal static CEconItem_Description Card(string name, bool foil = false)
    {
        CEconItem_Description card = Item(name, "item_class_2");
        card.tags.Add(new CEconItem_Tag { category = "cardborder", internal_name = foil ? "cardborder_1" : "cardborder_0" });
        return card;
    }

    internal static CEconItem_Description Gems()
    {
        CEconItem_Description gems = Item("753-Gems", "item_class_7");
        gems.marketable = false;
        return gems;
    }

    internal static CEconItem_Description Item(string marketHashName, string itemClass)
    {
        CEconItem_Description item = new() { market_hash_name = marketHashName, marketable = true };
        item.tags.Add(new CEconItem_Tag { category = "item_class", internal_name = itemClass });
        return item;
    }

    /// <summary>One inventory page holding <c>amount</c> of each description.</summary>
    internal static CEcon_GetInventoryItemsWithDescriptions_Response Page(
        params (CEconItem_Description Description, long Amount)[] items)
    {
        CEcon_GetInventoryItemsWithDescriptions_Response page = new();

        foreach (((CEconItem_Description description, long amount), int index) in items.Select((item, index) => (item, index)))
        {
            description.classid = (ulong)index + 1;
            page.descriptions.Add(description);
            page.assets.Add(new CEcon_Asset { assetid = (ulong)index + 1, classid = description.classid, amount = amount });
        }

        return page;
    }

    private InventoryValuation NewValuation() => new(_http, PricesPath, _clock, Logger.None);
}
