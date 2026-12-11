using System.Net;
using System.Text.Json;
using Presence.Notifications;
using Presence.Steam;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The sweep finds what Steam gives away, keeps the first-seen date, survives
/// a restart and a bad answer, and hands only new games to the auto-claim.
/// </summary>
public sealed class FreeGamesWatcherRefreshTests : IDisposable
{
    private const string Search = "search/results";
    private const string FreeToPlay = """{"10":{"success":true,"data":{"type":"game","name":"Ten","is_free":true}}}""";
    private const string Giveaway =
        """{"20":{"success":true,"data":{"type":"game","name":"Twenty","price_overview":{"discount_percent":100},"package_groups":[{"subs":[{"packageid":200,"price_in_cents_with_discount":0}]}]}}}""";
    private const string Paid = """{"30":{"success":true,"data":{"type":"game","name":"Thirty","price_overview":{"discount_percent":50}}}}""";

    private static readonly TimeSpan Poll = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(2);

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-free-").FullName;
    private readonly InstantClock _clock = new();
    private readonly StubHttp _http = new();

    public FreeGamesWatcherRefreshTests() => _http.Respond = SteamWith(10, 20, 30);

    private string CachePath => Path.Combine(_directory, "free-games.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task RefreshAsync_WithCandidates_PublishesOnlyTheConfirmedFreeGames()
    {
        FreeGamesWatcher watcher = CreateWatcher();

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal(
            [
                new FreeGame(10, "Ten", true, ManualClock.Start.ToString("O")),
                new FreeGame(20, "Twenty", false, ManualClock.Start.ToString("O"), 200),
            ],
            found);
        Assert.Equal(found, watcher.Current);
        Assert.Equal(ManualClock.Start, watcher.LastRefresh);
    }

    [Fact]
    public async Task RefreshAsync_PausesBetweenConfirmations()
    {
        FreeGamesWatcher watcher = CreateWatcher();

        await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([ConfirmDelay, ConfirmDelay, ConfirmDelay], _clock.Waits);
    }

    [Fact]
    public async Task RefreshAsync_WithMoreThanFortyCandidates_ConfirmsOnlyTheFirstForty()
    {
        _http.Respond = SteamWith([.. Enumerable.Range(1, 50).Select(id => (uint)id)]);
        FreeGamesWatcher watcher = CreateWatcher();

        await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal(40, Routes.Count(_http, "appdetails"));
    }

    [Fact]
    public async Task RefreshAsync_WhenOneAppDetailsFails_SkipsOnlyThatGame()
    {
        _http.Respond = Routes.By(
            (Search, Routes.Json(SearchBody(10, 20))),
            ("appids=10", Routes.Status(HttpStatusCode.TooManyRequests)),
            ("appids=20", Routes.Json(Giveaway)));
        FreeGamesWatcher watcher = CreateWatcher();

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([20u], found.Select(game => game.AppId));
    }

    [Fact]
    public async Task RefreshAsync_WhenAppDetailsIsNotJson_SkipsOnlyThatGame()
    {
        _http.Respond = Routes.By(
            (Search, Routes.Json(SearchBody(10, 20))),
            ("appids=10", Routes.Json("<html>busy</html>")),
            ("appids=20", Routes.Json(Giveaway)));
        FreeGamesWatcher watcher = CreateWatcher();

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([20u], found.Select(game => game.AppId));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task RefreshAsync_WhenTheSearchFails_KeepsThePreviousList(HttpStatusCode status)
    {
        FreeGamesWatcher watcher = CreateWatcher();
        await watcher.RefreshAsync(CancellationToken.None);
        _http.Respond = Routes.By((Search, Routes.Status(status)));

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([10u, 20u], found.Select(game => game.AppId));
        Assert.Equal([10u, 20u], watcher.Current.Select(game => game.AppId));
    }

    [Fact]
    public async Task RefreshAsync_ForAGameSeenBefore_KeepsItsFirstSeenDate()
    {
        FreeGamesWatcher watcher = CreateWatcher();
        await watcher.RefreshAsync(CancellationToken.None);
        _clock.Now = ManualClock.Start.AddDays(1);

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        string firstSeen = ManualClock.Start.ToString("O");
        Assert.All(found, game => Assert.Equal(firstSeen, game.FirstSeen));
        Assert.All(watcher.Current, game => Assert.Equal(firstSeen, game.FirstSeen));
        Assert.Equal(_clock.Now, watcher.LastRefresh);
    }

    [Fact]
    public async Task RefreshAsync_WithAutoClaimOn_HandsOnlyNewGamesToTheClaimHandler()
    {
        FreeGamesWatcher watcher = CreateWatcher();
        List<uint[]> claimed = [];
        watcher.ClaimHandler = (games, _) =>
        {
            claimed.Add([.. games.Select(game => game.AppId)]);
            return Task.CompletedTask;
        };
        watcher.SetAutoClaim(true);
        _http.Respond = SteamWith(10);
        await watcher.RefreshAsync(CancellationToken.None);
        _http.Respond = SteamWith(10, 20);

        await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([[10u], [20u]], claimed);
    }

    [Fact]
    public async Task RefreshAsync_WithAutoClaimOff_NeverCallsTheClaimHandler()
    {
        FreeGamesWatcher watcher = CreateWatcher();
        int calls = 0;
        watcher.ClaimHandler = (_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        };

        await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task RefreshAsync_WhenTheClaimHandlerFails_StillPublishesTheGames()
    {
        FreeGamesWatcher watcher = CreateWatcher(autoClaimDefault: true);
        watcher.ClaimHandler = (_, _) => throw new InvalidOperationException("worker gone");

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([10u, 20u], found.Select(game => game.AppId));
    }

    [Fact]
    public async Task RunAsync_AfterARestart_ServesTheCachedListWhenSteamIsDown()
    {
        await CreateWatcher().RefreshAsync(CancellationToken.None);
        _http.Respond = Routes.By((Search, Routes.Status(HttpStatusCode.ServiceUnavailable)));
        FreeGamesWatcher restarted = CreateWatcher();

        await RunOnceAsync(restarted);

        Assert.Equal([10u, 20u], restarted.Current.Select(game => game.AppId));
        Assert.Equal(200u, restarted.Current[1].PackageId);
    }

    [Theory]
    [InlineData("free-games.json", "{ not json")]
    [InlineData("free-games.json", "[]")]
    [InlineData("free-games-settings.json", "{ not json")]
    [InlineData("free-games-settings.json", "null")]
    public async Task RunAsync_WithACorruptOrEmptyCache_StartsFromDefaults(string file, string content)
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, file), content);
        _http.Respond = Routes.By((Search, Routes.Status(HttpStatusCode.ServiceUnavailable)));
        FreeGamesWatcher watcher = CreateWatcher();

        await RunOnceAsync(watcher);

        Assert.Empty(watcher.Current);
        Assert.False(watcher.AutoClaim);
    }

    [Fact]
    public async Task SetAutoClaim_IsRememberedAcrossARestart()
    {
        CreateWatcher().SetAutoClaim(true);
        FreeGamesWatcher restarted = CreateWatcher();

        await RunOnceAsync(restarted);

        Assert.True(restarted.AutoClaim);
    }

    [Fact]
    public void SetAutoClaim_ToTheCurrentValue_WritesNothing()
    {
        FreeGamesWatcher watcher = CreateWatcher();

        watcher.SetAutoClaim(false);

        Assert.False(File.Exists(Path.Combine(_directory, "free-games-settings.json")));
    }

    [Theory]
    [InlineData(5 * 3600 + 59 * 60 + 59, 1)]
    [InlineData(6 * 3600, 2)]
    public async Task RunAsync_SweepsAgainOnlyOnceSixHoursHavePassed(int secondsBetweenPolls, int expectedSweeps)
    {
        FreeGamesWatcher watcher = CreateWatcher();
        using CancellationTokenSource stop = new();
        _clock.StopAt(Poll, 2, stop, TimeSpan.FromSeconds(secondsBetweenPolls));

        await watcher.RunAsync(stop.Token);

        Assert.Equal(expectedSweeps, Routes.Count(_http, Search));
    }

    [Fact]
    public async Task RefreshAsync_WhenTheCacheCannotBeWritten_StillPublishesTheGames()
    {
        Directory.CreateDirectory(CachePath);
        FreeGamesWatcher watcher = CreateWatcher();

        IReadOnlyList<FreeGame> found = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal([10u, 20u], found.Select(game => game.AppId));
    }

    [Fact]
    public void SetAutoClaim_WhenTheSettingsCannotBeWritten_StillSwitches()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "free-games-settings.json"));
        FreeGamesWatcher watcher = CreateWatcher();

        watcher.SetAutoClaim(true);

        Assert.True(watcher.AutoClaim);
    }

    [Theory]
    [InlineData("""[{"subs":[{"packageid":7,"price_in_cents_with_discount":0}]}]""", 7u)]
    [InlineData("""[{"subs":[{"packageid":7,"price_in_cents_with_discount":499}]}]""", null)]
    [InlineData("""[1,{"title":"no subs"},{"subs":{}},{"subs":[2,{"packageid":0,"price_in_cents_with_discount":0},{"packageid":8,"price_in_cents_with_discount":0}]}]""", 8u)]
    [InlineData("""{}""", null)]
    [InlineData("""[{"subs":[{"packageid":"7","price_in_cents_with_discount":0}]}]""", null)]
    [InlineData("""[{"subs":[{"packageid":7,"price_in_cents_with_discount":"0"}]}]""", null)]
    public void ParseAppDetails_PicksTheFirstPackageSoldForNothing(string packageGroups, uint? expected)
    {
        string json = """{"5":{"data":{"type":"game","name":"Five","is_free":true,"package_groups":""" + packageGroups + "}}}";
        using var document = JsonDocument.Parse(json);

        FreeGame? game = FreeGamesWatcher.ParseAppDetails(5, document.RootElement, ManualClock.Start);

        Assert.Equal(expected, game?.PackageId);
    }

    [Theory]
    [InlineData("""{"5":{"data":{"name":"Untyped","is_free":true}}}""", "Untyped")]
    [InlineData("""{"5":{"data":{"type":"game","is_free":true}}}""", "App 5")]
    [InlineData("""{"5":{"data":{"type":"game","name":3,"is_free":true}}}""", "App 5")]
    public void ParseAppDetails_NamesTheGameOrFallsBackToItsId(string json, string expected)
    {
        using var document = JsonDocument.Parse(json);

        FreeGame? game = FreeGamesWatcher.ParseAppDetails(5, document.RootElement, ManualClock.Start);

        Assert.Equal(expected, game?.Name);
    }

    [Theory]
    [InlineData("""{"results_html":null}""")]
    [InlineData("""{"results_html":""}""")]
    [InlineData("")]
    public void ParseCandidates_WithNoRows_YieldsNothing(string response)
    {
        IReadOnlyList<uint> candidates = FreeGamesWatcher.ParseCandidates(response);

        Assert.Empty(candidates);
    }

    [Fact]
    public void ParseCandidates_SkipsAppIdZeroAndOverflow()
    {
        IReadOnlyList<uint> candidates = FreeGamesWatcher.ParseCandidates(
            """<a data-ds-appid="0"></a><a data-ds-appid="99999999999"></a><a data-ds-appid="4294967295"></a>""");

        Assert.Equal([uint.MaxValue], candidates);
    }

    private static string SearchBody(params uint[] appIds) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["results_html"] = string.Concat(appIds.Select(id => $"<a data-ds-appid=\"{id}\">row</a>")),
        });

    private static Func<HttpRequestMessage, HttpResponseMessage> SteamWith(params uint[] appIds) =>
        Routes.By(
            (Search, Routes.Json(SearchBody(appIds))),
            ("appids=10", Routes.Json(FreeToPlay)),
            ("appids=20", Routes.Json(Giveaway)),
            ("appids=30", Routes.Json(Paid)));

    private async Task RunOnceAsync(FreeGamesWatcher watcher)
    {
        using CancellationTokenSource stop = new();
        _clock.StopAt(Poll, 1, stop);
        await watcher.RunAsync(stop.Token);
    }

    private FreeGamesWatcher CreateWatcher(bool autoClaimDefault = false) =>
        new(_http, CachePath, new DiscordNotifier(null, Logger.None), _clock, Logger.None, autoClaimDefault);
}
