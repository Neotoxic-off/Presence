using System.Net;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Steam.Insights;
using Serilog.Core;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Patch-note polling: one cache per app for every account, a per-tick call
/// budget, a silent first read, and one notification per new gid of an idled game.
/// </summary>
public sealed class NewsWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-news-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeLiveAccounts _accounts = new();
    private readonly FakeLiveAccount _alice = new() { IdledAppIds = [730] };
    private readonly StubHttp _http = new();
    private readonly JsonFileAccountRepository _repository;
    private readonly LibraryPlaytime _playtime;
    private readonly Dictionary<uint, string[]> _gids = new() { [730] = ["1"] };

    public NewsWatcherTests()
    {
        _repository = new JsonFileAccountRepository(Path.Combine(_directory, "accounts.json"), Logger.None);
        _repository.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        _accounts.Live["alice"] = _alice;
        _playtime = new LibraryPlaytime(_clock);
        _http.Respond = request => StubHttp.Json(NewsJson(AppIdOf(request)));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Tick_FirstRead_CachesTheNewsSilently()
    {
        NewsWatcher watcher = NewWatcher();

        await watcher.TickAsync(CancellationToken.None);

        Assert.Equal(["1"], watcher.Find(730)?.Items.Select(item => item.Gid));
        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task Tick_NewAnnouncementOfAnIdledGame_NotifiesOnce()
    {
        NewsWatcher watcher = NewWatcher();
        await watcher.TickAsync(CancellationToken.None);
        _gids[730] = ["2", "1"];
        _clock.Advance(NewsWatcher.RefreshInterval);

        await watcher.TickAsync(CancellationToken.None);
        _clock.Advance(NewsWatcher.RefreshInterval);
        await watcher.TickAsync(CancellationToken.None);

        Assert.Equal([("Game 730 updated", "**Patch 2**", DiscordNotifier.Pink)], _alice.Notifications);
        Assert.Equal(["https://store.steampowered.com/news/2"], _alice.NotificationUrls);
        Assert.Equal([("info", "Game 730 posted news — Patch 2")], _alice.Events);
    }

    [Fact]
    public async Task Tick_BeforeTheRefreshInterval_DoesNotCallSteamAgain()
    {
        NewsWatcher watcher = NewWatcher();
        await watcher.TickAsync(CancellationToken.None);
        _clock.Advance(NewsWatcher.RefreshInterval - TimeSpan.FromMinutes(1));

        await watcher.TickAsync(CancellationToken.None);

        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Tick_GameNoRunningAccountIdles_IsCachedButNotNotified()
    {
        _alice.IdledAppIds = [440];
        NewsWatcher watcher = NewWatcher();
        await watcher.TickAsync(CancellationToken.None);
        _gids[730] = ["2", "1"];
        _clock.Advance(NewsWatcher.RefreshInterval);

        await watcher.TickAsync(CancellationToken.None);

        Assert.Equal("2", watcher.Find(730)?.Items[0].Gid);
        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task Tick_ManyGames_StaysWithinTheCallBudget()
    {
        _repository.Upsert(new AccountRecord
        {
            Username = "alice",
            AppId = 730,
            ExtraAppIds = [.. Enumerable.Range(1, 20).Select(appId => (uint)appId)],
        });
        NewsWatcher watcher = NewWatcher();

        await watcher.TickAsync(CancellationToken.None);
        await watcher.TickAsync(CancellationToken.None);

        Assert.Equal(2 * NewsWatcher.MaxFetchesPerTick, _http.Requests.Count);
        Assert.Equal(2 * NewsWatcher.MaxFetchesPerTick, _http.Requests.Select(request => request.Uri).Distinct().Count());
    }

    [Fact]
    public async Task Tick_MoreGamesThanOneRefreshCanRead_ReadsEveryGameInTurn()
    {
        _repository.Upsert(new AccountRecord
        {
            Username = "alice",
            AppId = 730,
            ExtraAppIds = [.. Enumerable.Range(1, 80).Select(appId => (uint)appId)],
        });
        NewsWatcher watcher = NewWatcher();

        foreach (int _ in Enumerable.Range(0, 14))
        {
            await watcher.TickAsync(CancellationToken.None);
            _clock.Advance(NewsWatcher.TickInterval);
        }

        Assert.Equal(81, _http.Requests.Select(request => request.Uri).Distinct().Count());
    }

    [Fact]
    public async Task Tick_OldAnnouncementSeenForTheFirstTime_IsNotNotified()
    {
        NewsWatcher watcher = NewWatcher();
        await watcher.TickAsync(CancellationToken.None);
        _gids[730] = ["1", "0"];
        _clock.Advance(NewsWatcher.RefreshInterval);

        await watcher.TickAsync(CancellationToken.None);

        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task Tick_RecentlyPlayedGame_IsReadToo()
    {
        _alice.OwnedGames = new CPlayer_GetOwnedGames_Response();
        _alice.OwnedGames.games.Add(new CPlayer_GetOwnedGames_Response.Game { appid = 570, playtime_2weeks = 30 });
        _alice.OwnedGames.games.Add(new CPlayer_GetOwnedGames_Response.Game { appid = 10, playtime_2weeks = 0 });
        NewsWatcher watcher = NewWatcher();

        await watcher.TickAsync(CancellationToken.None);

        Assert.Equal([570u, 730u], _http.Requests.Select(AppIdOf).Order());
    }

    [Fact]
    public async Task Tick_AfterARestart_RemembersTheGidsSeen()
    {
        await NewWatcher().TickAsync(CancellationToken.None);
        _clock.Advance(NewsWatcher.RefreshInterval);

        await NewWatcher().TickAsync(CancellationToken.None);

        Assert.Empty(_alice.Notifications);
        Assert.Equal(2, _http.Requests.Count);
    }

    [Fact]
    public async Task Tick_SteamFails_KeepsNothingAndTriesAgainNextTick()
    {
        _http.Respond = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        NewsWatcher watcher = NewWatcher();

        await watcher.TickAsync(CancellationToken.None);
        await watcher.TickAsync(CancellationToken.None);

        Assert.Null(watcher.Find(730));
        Assert.Equal(2, _http.Requests.Count);
    }

    [Fact]
    public async Task Headlines_AreTheNewestItemPerApp_NewestFirst()
    {
        _repository.Upsert(new AccountRecord { Username = "alice", AppId = 730, ExtraAppIds = [440] });
        _gids[440] = ["9"];
        NewsWatcher watcher = NewWatcher();

        await watcher.TickAsync(CancellationToken.None);

        Assert.Equal(
            [new NewsHeadline(440, "9", "Patch 9", Date("9")), new NewsHeadline(730, "1", "Patch 1", Date("1"))],
            watcher.Headlines());
    }

    private NewsWatcher NewWatcher() => new(
        _http,
        _accounts,
        _repository,
        _playtime,
        new JsonStateFile<Dictionary<uint, AppNews>>(Path.Combine(_directory, "news-cache.json"), Logger.None),
        _clock,
        Logger.None);

    private static uint AppIdOf(HttpRequestMessage request) => AppIdOf(request.RequestUri);

    private static uint AppIdOf(RecordedRequest request) => AppIdOf(request.Uri);

    private static uint AppIdOf(Uri? uri) =>
        uint.Parse(
            System.Web.HttpUtility.ParseQueryString(uri?.Query ?? string.Empty)["appid"] ?? "0",
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Gid 1 is dated at the clock start, each gid an hour apart.</summary>
    private static DateTimeOffset Date(string gid) => ManualClock.Start.AddHours(int.Parse(gid, System.Globalization.CultureInfo.InvariantCulture) - 1);

    private string NewsJson(uint appId)
    {
        IEnumerable<string> items = _gids.GetValueOrDefault(appId, []).Select(gid =>
            $$"""{"gid":"{{gid}}","title":"Patch {{gid}}","url":"https://store.steampowered.com/news/{{gid}}","contents":"notes","date":{{Date(gid).ToUnixTimeSeconds()}}}""");
        return $$$"""{"appnews":{"appid":{{{appId}}},"newsitems":[{{{string.Join(',', items)}}}]}}""";
    }
}
