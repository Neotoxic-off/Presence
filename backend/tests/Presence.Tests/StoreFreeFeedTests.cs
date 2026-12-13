using Presence.Steam;
using SteamKit2.Internal;
using Xunit;
using static Presence.Tests.StoreItems;

namespace Presence.Tests;

/// <summary>The free-games feed over the Steam connection: what a store item means, and how the sources combine.</summary>
public sealed class StoreFreeFeedTests
{
    private static readonly DateTimeOffset Now = ManualClock.Start;
    private static readonly string Seen = Now.ToString("O");

    // FreeGame is internal: the expected game travels as its record text.
    public static TheoryData<StoreItem, string?> Items => new()
    {
        { Game(10, "Ten", isFree: true), new FreeGame(10, "Ten", true, Seen).ToString() },
        { Game(20, "Twenty", discount: 100, package: 200), new FreeGame(20, "Twenty", false, Seen, 200).ToString() },
        { Temporarily(Game(30, "Thirty", isFree: true)), new FreeGame(30, "Thirty", false, Seen).ToString() },
        { Dlc(40, "Forty", parent: 4, package: 400), new FreeGame(40, "Forty", true, Seen, 400, 4).ToString() },
        { Game(50, "Fifty", discount: 50, package: 500), null },
        { Game(60, "", isFree: true), new FreeGame(60, "App 60", true, Seen).ToString() },
        { Item(70, "Soundtrack", EStoreAppType.k_EStoreAppType_Music, true, 0, null), null },
        { Failed(Game(80, "Eighty", isFree: true)), null },
        { Game(0, "Zero", isFree: true), null },
    };

    [Theory]
    [MemberData(nameof(Items))]
    public void Parse_ReadsGiveawaysFreeToPlayAndDlc(StoreItem item, string? expected) =>
        Assert.Equal(expected, StoreFreeFeed.Parse(item, Now)?.ToString());

    [Fact]
    public void FreePackage_TakesAZeroPricedPurchaseOptionWhenTheBestIsPaid()
    {
        StoreItem item = Game(10, "Ten", discount: 50, package: 100);
        item.purchase_options.Add(new StoreItem.PurchaseOption { packageid = 101, final_price_in_cents = 0 });

        Assert.Equal(101u, StoreFreeFeed.FreePackage(item));
    }

    [Fact]
    public async Task SweepAsync_CombinesTheQueryGiveawaysWithTheSearchCandidatesOncePerApp()
    {
        FakeStoreSession store = new()
        {
            QueryPages = [[Game(10, "Ten", isFree: true), Game(20, "Twenty", discount: 100, package: 200)]],
            Items = [Game(20, "Twenty", discount: 100, package: 200), Game(30, "Thirty", isFree: true), Game(31, "Paid", discount: 10)],
        };

        IReadOnlyList<FreeGame>? games = await StoreFreeFeed.SweepAsync(store, [20, 30, 31, 30], Now);

        // The query's plain free-to-play title stays out; the search's is kept, as the web sweep keeps it.
        Assert.Equal([20u, 30u], games?.Select(game => game.AppId));
        Assert.Equal([[30u, 31u]], store.ItemCalls);
    }

    [Fact]
    public async Task SweepAsync_ReadsAtMostTwoQueryPagesAndFortyCandidates()
    {
        FakeStoreSession store = new()
        {
            QueryPages = [.. Enumerable.Range(0, 3).Select(page => Page(page * StoreFreeFeed.PageSize))],
        };

        await StoreFreeFeed.SweepAsync(store, [.. Enumerable.Range(1000, 60).Select(id => (uint)id)], Now);

        Assert.Equal([(0, 50), (50, 50)], store.Queries);
        Assert.Equal(StoreFreeFeed.MaxCandidates, store.ItemCalls.Sum(call => call.Length));
    }

    [Fact]
    public async Task SweepAsync_NamesTheBaseGameOfAListedDlc()
    {
        FakeStoreSession store = new()
        {
            QueryPages = [[Temporarily(Dlc(40, "Forty", parent: 4))]],
            Items = [Game(4, "Four")],
        };

        IReadOnlyList<FreeGame>? games = await StoreFreeFeed.SweepAsync(store, [], Now);

        Assert.Equal("Four", Assert.Single(games ?? []).BaseName);
    }

    [Fact]
    public async Task SweepAsync_WhenSteamAnswersNothing_IsNull()
    {
        FakeStoreSession store = new() { QueryPages = null, Items = null };

        Assert.Null(await StoreFreeFeed.SweepAsync(store, [10], Now));
    }

    private static StoreItem Temporarily(StoreItem item)
    {
        item.is_free_temporarily = true;
        return item;
    }

    private static StoreItem Failed(StoreItem item)
    {
        item.success = 2;
        return item;
    }

    private static List<StoreItem> Page(int first) =>
        [.. Enumerable.Range(first, StoreFreeFeed.PageSize).Select(id => Game((uint)id + 1, $"G{id}", discount: 100))];
}
