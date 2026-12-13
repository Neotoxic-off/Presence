using System.Net;
using System.Text.Json;
using Presence.Steam;
using Serilog.Core;
using Xunit;
using static Presence.Tests.StoreItems;

namespace Presence.Tests;

/// <summary>The sweep over a logged-on account's Steam connection, and the web fallback without one.</summary>
public sealed class FreeGamesWatcherStoreTests : IDisposable
{
    private const string Search = "search/results";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-free-store-").FullName;
    private readonly InstantClock _clock = new();
    private readonly StubHttp _http = new();
    private readonly FakeStoreSession _store = new();

    public FreeGamesWatcherStoreTests()
    {
        _http.Respond = Routes.By(
            (Search, Routes.Json(JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["results_html"] = "<a data-ds-appid=\"30\"></a>",
            }))),
            ("appids=30", Routes.Json("""{"30":{"data":{"type":"game","name":"Thirty","is_free":true}}}""")));
        _store.QueryPages = [[Game(20, "Twenty", discount: 100, package: 200)]];
        _store.Items = [Game(30, "Thirty", isFree: true)];
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task RefreshAsync_WithAStoreSession_ConfirmsOverSteamWithoutAppDetails()
    {
        FreeGamesWatcher watcher = Watcher(() => _store);

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([20u, 30u], found.Select(game => game.AppId));
        Assert.Equal(0, Routes.Count(_http, "appdetails"));
    }

    [Fact]
    public async Task RefreshAsync_WhenTheSearchFails_StillSweepsOverSteam()
    {
        _http.Respond = Routes.By((Search, Routes.Status(HttpStatusCode.TooManyRequests)));

        IReadOnlyList<FreeGame> found = await Watcher(() => _store).RefreshAsync(CancellationToken.None);

        Assert.Equal([20u], found.Select(game => game.AppId));
    }

    [Fact]
    public async Task RefreshAsync_WhenSteamAnswersNothing_KeepsThePreviousList()
    {
        FreeGamesWatcher watcher = Watcher(() => _store);
        await watcher.RefreshAsync(CancellationToken.None);
        _store.QueryPages = null;
        _store.Items = null;

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([20u, 30u], found.Select(game => game.AppId));
    }

    [Fact]
    public async Task RefreshAsync_WithNoAccountLoggedOn_FallsBackToTheWeb()
    {
        IReadOnlyList<FreeGame> found = await Watcher(() => null).RefreshAsync(CancellationToken.None);

        Assert.Equal([30u], found.Select(game => game.AppId));
        Assert.Empty(_store.Queries);
    }

    [Fact]
    public async Task AddFoundAsync_WithAutoClaimOn_HandsTheMergedListToTheClaim()
    {
        FreeGamesWatcher watcher = Watcher(() => _store);
        await watcher.RefreshAsync(CancellationToken.None);
        watcher.SetAutoClaim(true);
        List<uint> claimed = [];
        watcher.ClaimHandler = (games, _) =>
        {
            claimed.AddRange(games.Select(game => game.AppId));
            return Task.CompletedTask;
        };

        await watcher.AddFoundAsync([new FreeGame(20, "Twenty", false, "x"), new FreeGame(50, "Fifty", false, "x", 500)], CancellationToken.None);
        await watcher.AddFoundAsync([new FreeGame(50, "Fifty", false, "x", 500)], CancellationToken.None);

        Assert.Equal([20u, 30u, 50u], claimed);
    }

    private FreeGamesWatcher Watcher(Func<IStoreSession?> source) =>
        new(_http, Path.Combine(_directory, "free.json"), TestNotifier.Silent(_directory), _clock, Logger.None)
        {
            StoreSource = source,
        };
}
