using System.Net;
using Presence.Steam;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The game picker browses SteamSpy's dump (cached a week, topped up in the
/// background) and searches the store live, hiding DLC.
/// </summary>
public sealed class SteamAppCatalogTests : IDisposable
{
    private const string SteamSpyPage0 = "steamspy.com/api.php?request=all&page=0";
    private const string SteamSpyPage1 = "steamspy.com/api.php?request=all&page=1";
    private const string SteamSpyPage2 = "steamspy.com/api.php?request=all&page=2";
    private const string StoreSearch = "storesearch";
    private const string FirstPage = """{"10":{"appid":10,"name":"Ten"},"20":{"appid":20,"name":" Twenty "}}""";
    private const string CachedCatalog = """{"pages":20,"entries":[{"appId":7,"name":"Cached"}]}""";

    private static readonly TimeSpan SteamSpyPageDelay = TimeSpan.FromSeconds(61);

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-catalog-").FullName;
    private readonly InstantClock _clock = new();
    private readonly StubHttp _http = new();

    private string CachePath => Path.Combine(_directory, "app-catalog.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task SearchAsync_WithAnEmptyQuery_BrowsesTheFirstSteamSpyPageTrimmed()
    {
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(FirstPage)));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync("  ", 0, 60, CancellationToken.None);

        Assert.Equal((2, 0, 60), (page.Total, page.Page, page.PageSize));
        Assert.Equal([new CatalogEntry(10, "Ten"), new CatalogEntry(20, "Twenty")], page.Items);
    }

    [Theory]
    [InlineData(0, 1, new uint[] { 10 })]
    [InlineData(1, 1, new uint[] { 20 })]
    [InlineData(2, 1, new uint[0])]
    [InlineData(0, 100, new uint[] { 10, 20 })]
    public async Task SearchAsync_Browsing_ReturnsTheRequestedSlice(int pageIndex, int pageSize, uint[] expected)
    {
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(FirstPage)));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync(null, pageIndex, pageSize, CancellationToken.None);

        Assert.Equal(2, page.Total);
        Assert.Equal(expected, page.Items.Select(entry => entry.AppId));
    }

    [Fact]
    public async Task SearchAsync_SkipsMalformedSteamSpyEntries()
    {
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(
            """
            {"a":{"appid":0,"name":"Zero"},"b":{"name":"No id"},"c":{"appid":3,"name":"  "},"d":{"appid":4},
             "e":{"appid":"5","name":"Text id"},"f":42,"g":{"appid":6,"name":7},"h":{"appid":8,"name":"Kept"}}
            """)));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Equal([new CatalogEntry(8, "Kept")], page.Items);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task SearchAsync_WhenSteamSpyIsNotAnObject_ThrowsJsonException(string body)
    {
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(body)));
        using SteamAppCatalog catalog = CreateCatalog();

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(
            () => catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None));
    }

    [Fact]
    public async Task SearchAsync_WhenSteamSpyIsDown_ThrowsHttpRequestException()
    {
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Status(HttpStatusCode.ServiceUnavailable)));
        using SteamAppCatalog catalog = CreateCatalog();

        await Assert.ThrowsAsync<HttpRequestException>(
            () => catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None));
    }

    [Fact]
    public async Task SearchAsync_AfterARestart_BrowsesTheDiskCacheWithoutSteamSpy()
    {
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(FirstPage)));
        using (SteamAppCatalog first = CreateCatalog())
        {
            await first.SearchAsync(string.Empty, 0, 60, CancellationToken.None);
        }

        _http.Respond = Routes.By();
        using SteamAppCatalog restarted = CreateCatalog();

        CatalogPage page = await restarted.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Equal([10u, 20u], page.Items.Select(entry => entry.AppId));
    }

    [Theory]
    [InlineData(7 * 24 * 3600, 7u)]
    [InlineData(7 * 24 * 3600 + 1, 10u)]
    public async Task SearchAsync_UsesTheDiskCacheForExactlySevenDays(int ageSeconds, uint expectedFirst)
    {
        await File.WriteAllTextAsync(CachePath, CachedCatalog);
        File.SetLastWriteTimeUtc(CachePath, ManualClock.Start.UtcDateTime);
        _clock.Now = ManualClock.Start.AddSeconds(ageSeconds);
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(FirstPage)));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Equal(expectedFirst, page.Items[0].AppId);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"pages":1,"entries":[]}""")]
    public async Task SearchAsync_WithAnUnusableDiskCache_RefetchesFromSteamSpy(string cache)
    {
        await File.WriteAllTextAsync(CachePath, cache);
        File.SetLastWriteTimeUtc(CachePath, ManualClock.Start.UtcDateTime);
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(FirstPage)));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task SearchAsync_WhenTheCacheCannotBeWritten_StillBrowses()
    {
        Directory.CreateDirectory(CachePath);
        _http.Respond = Routes.By((SteamSpyPage0, Routes.Json(FirstPage)));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task SearchAsync_TopsUpTheNextPagesInTheBackground()
    {
        // Page 2 failing ends the top-up before it writes anything else, so the test owns the folder again.
        TaskCompletionSource lastPageAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = Routes.By(
            (SteamSpyPage0, Routes.Json(FirstPage)),
            (SteamSpyPage1, Routes.Json("""{"30":{"appid":30,"name":"Thirty"},"10":{"appid":10,"name":"Ten"}}""")),
            (SteamSpyPage2, () =>
            {
                lastPageAsked.TrySetResult();
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }
        ));
        using SteamAppCatalog catalog = CreateCatalog();
        await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        await lastPageAsked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        CatalogPage page = await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Equal([10u, 20u, 30u], page.Items.Select(entry => entry.AppId));
        Assert.Contains(SteamSpyPageDelay, _clock.Waits);
    }

    [Fact]
    public async Task SearchAsync_WhenTheTopUpFails_KeepsThePartialList()
    {
        TaskCompletionSource secondPageAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = Routes.By(
            (SteamSpyPage0, Routes.Json(FirstPage)),
            (SteamSpyPage1, () =>
            {
                secondPageAsked.TrySetResult();
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }
        ));
        using SteamAppCatalog catalog = CreateCatalog();
        await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        await secondPageAsked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        CatalogPage page = await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task SearchAsync_WithAFullCache_NeverTopsUp()
    {
        await File.WriteAllTextAsync(CachePath, CachedCatalog);
        File.SetLastWriteTimeUtc(CachePath, ManualClock.Start.UtcDateTime);
        using SteamAppCatalog catalog = CreateCatalog();

        await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);
        await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        Assert.Empty(_http.Requests);
    }

    [Theory]
    [InlineData("7", "Cached")]
    [InlineData(" 99 ", "99")]
    public async Task SearchAsync_WithANumericQuery_ResolvesTheAppIdDirectly(string query, string expectedName)
    {
        await File.WriteAllTextAsync(CachePath, CachedCatalog);
        File.SetLastWriteTimeUtc(CachePath, ManualClock.Start.UtcDateTime);
        using SteamAppCatalog catalog = CreateCatalog();
        await catalog.SearchAsync(string.Empty, 0, 60, CancellationToken.None);

        CatalogPage page = await catalog.SearchAsync(query, 3, 10, CancellationToken.None);

        Assert.Equal(1, page.Total);
        Assert.Equal(0, page.Page);
        Assert.Equal(expectedName, Assert.Single(page.Items).Name);
    }

    [Fact]
    public async Task SearchAsync_WithText_HidesDlcAndNonAppResults()
    {
        _http.Respond = Routes.By(
            (StoreSearch, Routes.Json(
                """{"items":[{"id":1,"name":"Game","type":"app"},{"id":2,"name":"Dlc","type":"app"},{"id":3,"name":"Bundle","type":"sub"},{"id":4,"name":"Untyped"}]}""")),
            ("appids=1", Routes.Json("""{"1":{"success":true,"data":{"type":"game"}}}""")),
            ("appids=2", Routes.Json("""{"2":{"success":true,"data":{"type":"dlc"}}}""")),
            ("appids=4", Routes.Json("""{"4":{"success":true,"data":{"type":"game"}}}""")));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync("half life", 0, 60, CancellationToken.None);

        Assert.Equal([new CatalogEntry(1, "Game"), new CatalogEntry(4, "Untyped")], page.Items);
        Assert.Contains(_http.Requests, request => request.Uri?.Query.Contains("term=half%20life", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"1":{"success":false}}""")]
    [InlineData("""{"1":false}""")]
    [InlineData("""{"1":{"data":[]}}""")]
    [InlineData("""{"1":{"data":{"type":5}}}""")]
    [InlineData("{ not json")]
    public async Task SearchAsync_WhenTheTypeIsUnknown_KeepsTheResult(string appDetails)
    {
        _http.Respond = Routes.By(
            (StoreSearch, Routes.Json("""{"items":[{"id":1,"name":"Game","type":"app"}]}""")),
            ("appids=1", Routes.Json(appDetails)));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync("game", 0, 60, CancellationToken.None);

        Assert.Equal([new CatalogEntry(1, "Game")], page.Items);
    }

    [Fact]
    public async Task SearchAsync_RemembersTheTypeOfAnAppAlreadyChecked()
    {
        _http.Respond = Routes.By(
            (StoreSearch, Routes.Json("""{"items":[{"id":2,"name":"Dlc","type":"app"}]}""")),
            ("appids=2", Routes.Json("""{"2":{"success":true,"data":{"type":"dlc"}}}""")));
        using SteamAppCatalog catalog = CreateCatalog();
        await catalog.SearchAsync("dlc", 0, 60, CancellationToken.None);

        CatalogPage page = await catalog.SearchAsync("dlc", 0, 60, CancellationToken.None);

        Assert.Empty(page.Items);
        Assert.Equal(1, Routes.Count(_http, "appids=2"));
    }

    [Fact]
    public async Task SearchAsync_WhenTheStoreFindsNothing_ReturnsAnEmptyPage()
    {
        _http.Respond = Routes.By((StoreSearch, Routes.Json("{}")));
        using SteamAppCatalog catalog = CreateCatalog();

        CatalogPage page = await catalog.SearchAsync("nothing", 0, 60, CancellationToken.None);

        Assert.Equal(0, page.Total);
        Assert.Empty(page.Items);
    }

    private SteamAppCatalog CreateCatalog() => new(_http, CachePath, _clock, Logger.None);
}
