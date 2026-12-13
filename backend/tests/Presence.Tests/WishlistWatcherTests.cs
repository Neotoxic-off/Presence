using System.Net;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Steam.Insights;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The wishlist sweep: Web API wishlist, prices over the account's session,
/// silent baseline, one alert per sweep for new discounts only, remembered across restarts.
/// </summary>
public sealed class WishlistWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-wishlist-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeLiveAccounts _accounts = new();
    private readonly FakeLiveAccount _alice = new();
    private readonly StubHttp _http = new();
    private readonly JsonFileAccountRepository _repository;

    public WishlistWatcherTests()
    {
        _repository = new JsonFileAccountRepository(Path.Combine(_directory, "accounts.json"), Logger.None);
        _repository.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        _accounts.Live["alice"] = _alice;
        _http.Respond = _ => StubHttp.Json(WishlistJson(10, 11));
        _alice.StoreItems = new() { [10] = FakeLiveAccount.Priced(10, 0), [11] = FakeLiveAccount.Priced(11, 0) };
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Tick_FirstSweep_ReportsTheSalesSilently()
    {
        _alice.StoreItems![10] = FakeLiveAccount.Priced(10, 50);
        WishlistWatcher watcher = NewWatcher();

        await watcher.TickAsync(CancellationToken.None);

        WishlistReport report = watcher.Report("alice") ?? throw new InvalidOperationException("no report");
        Assert.Equal(2, report.WishlistCount);
        Assert.Equal([10u], report.OnSale.Select(game => game.AppId));
        Assert.Equal(ManualClock.Start, report.ReadAt);
        Assert.Empty(_alice.Notifications);
        Assert.Equal(
            $"https://api.steampowered.com/IWishlistService/GetWishlist/v1/?steamid={FakeLiveAccount.Self}",
            Assert.Single(_http.Requests).Uri?.AbsoluteUri);
    }

    [Fact]
    public async Task Tick_NewSaleAfterTheInterval_AlertsOnceForThatGame()
    {
        _alice.StoreItems![10] = FakeLiveAccount.Priced(10, 50);
        WishlistWatcher watcher = NewWatcher();
        await watcher.TickAsync(CancellationToken.None);
        _alice.StoreItems[11] = FakeLiveAccount.Priced(11, 100, finalCents: 0);
        _clock.Advance(WishlistWatcher.SweepInterval);

        await watcher.TickAsync(CancellationToken.None);

        (string title, _, uint color) = Assert.Single(_alice.Notifications);
        Assert.Equal("Free on your wishlist", title);
        Assert.Equal(DiscordNotifier.Orange, color);
        Assert.Equal([("info", "Free on your wishlist — Game 11 −100 %")], _alice.Events);
    }

    [Fact]
    public async Task Tick_BeforeTheInterval_DoesNotSweepAgain()
    {
        WishlistWatcher watcher = NewWatcher();
        await watcher.TickAsync(CancellationToken.None);
        _clock.Advance(WishlistWatcher.SweepInterval - TimeSpan.FromMinutes(1));

        await watcher.TickAsync(CancellationToken.None);

        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Tick_SameSaleAfterARestart_DoesNotAlertAgain()
    {
        _alice.StoreItems![10] = FakeLiveAccount.Priced(10, 50);
        await NewWatcher().TickAsync(CancellationToken.None);
        await NewWatcher().TickAsync(CancellationToken.None);
        _alice.StoreItems[10] = FakeLiveAccount.Priced(10, 50);

        await NewWatcher().TickAsync(CancellationToken.None);

        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task Tick_WishlistReadsEmptyOnce_KeepsTheBaseline()
    {
        _alice.StoreItems![10] = FakeLiveAccount.Priced(10, 50);
        WishlistWatcher watcher = NewWatcher();
        await watcher.TickAsync(CancellationToken.None);
        _http.Respond = _ => StubHttp.Json("""{"response":{}}""");
        _clock.Advance(WishlistWatcher.SweepInterval);
        await watcher.TickAsync(CancellationToken.None);
        _http.Respond = _ => StubHttp.Json(WishlistJson(10, 11));
        _clock.Advance(WishlistWatcher.SweepInterval);

        await watcher.TickAsync(CancellationToken.None);

        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task Sweep_DeletedAccount_IsDroppedFromTheSavedDiscounts()
    {
        StateFile().Save(new() { ["ghost"] = new() { [10] = 50 } });

        await NewWatcher().SweepAsync(_alice, CancellationToken.None);

        Assert.Equal(["alice"], StateFile().Load().Keys);
    }

    [Fact]
    public async Task Tick_StoppedAccount_IsNotSwept()
    {
        _accounts.Live.Clear();

        await NewWatcher().TickAsync(CancellationToken.None);

        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Tick_ManyAccounts_SweepsAFewPerTick()
    {
        foreach (int index in Enumerable.Range(0, WishlistWatcher.MaxAccountsPerTick + 2))
        {
            _accounts.Live[$"user{index}"] = new FakeLiveAccount { Username = $"user{index}" };
        }

        await NewWatcher().TickAsync(CancellationToken.None);

        Assert.Equal(WishlistWatcher.MaxAccountsPerTick, _http.Requests.Count);
    }

    [Fact]
    public async Task Sweep_WishlistUnreadable_AnswersNullAndKeepsNoReport()
    {
        _http.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        WishlistWatcher watcher = NewWatcher();

        Assert.Null(await watcher.SweepAsync(_alice, CancellationToken.None));
        Assert.Null(watcher.Report("alice"));
    }

    [Fact]
    public async Task Sweep_StoreSilent_AnswersNull()
    {
        _alice.StoreItems = null;

        Assert.Null(await NewWatcher().SweepAsync(_alice, CancellationToken.None));
    }

    [Fact]
    public async Task Sweep_LongWishlist_AsksTheStoreInBatches()
    {
        _http.Respond = _ => StubHttp.Json(WishlistJson([.. Enumerable.Range(1, 250).Select(appId => (uint)appId)]));

        await NewWatcher().SweepAsync(_alice, CancellationToken.None);

        Assert.Equal([100, 100, 50], _alice.StoreReads.Select(batch => batch.Count));
    }

    [Theory]
    [InlineData("""{"response":{}}""", "")]
    [InlineData("""{"other":1}""", "")]
    [InlineData("""[1]""", "")]
    [InlineData("""{"response":[]}""", "")]
    [InlineData("""{"response":{"items":[1,"x",null,{"appid":"7"},{"appid":5}]}}""", "5")]
    [InlineData("""{"response":{"items":[{"appid":30,"priority":2},{"appid":20,"priority":1},{"appid":0},{"appid":20,"priority":3}]}}""", "20,30")]
    public void WishlistAppIds_ReadsByPriority_PrivateIsEmpty(string body, string expected) =>
        Assert.Equal(expected, string.Join(',', WishlistWatcher.WishlistAppIds(body)));

    [Fact]
    public void WishlistAppIds_HugeWishlist_IsBounded()
    {
        string body = WishlistJson([.. Enumerable.Range(1, WishlistWatcher.MaxWishlistGames + 10).Select(appId => (uint)appId)]);

        Assert.Equal(WishlistWatcher.MaxWishlistGames, WishlistWatcher.WishlistAppIds(body).Count);
    }

    private JsonStateFile<Dictionary<string, Dictionary<uint, int>>> StateFile() =>
        new(Path.Combine(_directory, "wishlist-discounts.json"), Logger.None);

    private WishlistWatcher NewWatcher() => new(_http, _accounts, _repository, StateFile(), _clock, Logger.None);

    private static string WishlistJson(params uint[] appIds) =>
        $$$"""{"response":{"items":[{{{string.Join(',', appIds.Select((appId, index) => $$"""{"appid":{{appId}},"priority":{{index}}}"""))}}}]}}""";
}
