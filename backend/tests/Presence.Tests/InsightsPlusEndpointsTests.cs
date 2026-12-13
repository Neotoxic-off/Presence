using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Steam.Insights;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The wishlist, playtime, health and news routes on a real host, with the
/// live Steam session replaced by <see cref="FakeLiveAccount"/> and the Web API by <see cref="StubHttp"/>.
/// </summary>
public sealed class InsightsPlusEndpointsTests : IAsyncLifetime
{
    private readonly FakeLiveAccounts _accounts = new();
    private readonly FakeLiveAccount _alice = new();
    private readonly StubHttp _http = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync(_http, services => services.AddSingleton<ILiveAccounts>(_accounts));
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 730 });
        _accounts.Live["alice"] = _alice;
        _alice.StoreItems = new() { [10] = FakeLiveAccount.Priced(10, 75), [11] = FakeLiveAccount.Priced(11, 0) };
        _alice.OwnedGames = new CPlayer_GetOwnedGames_Response();
        _alice.OwnedGames.games.Add(new CPlayer_GetOwnedGames_Response.Game { appid = 730, name = "Counter-Strike 2", playtime_forever = 600, playtime_2weeks = 60, rtime_last_played = 1_765_000_000 });
        _http.Respond = request => request.RequestUri?.AbsolutePath switch
        {
            "/IWishlistService/GetWishlist/v1/" => StubHttp.Json("""{"response":{"items":[{"appid":10,"priority":1},{"appid":11,"priority":2}]}}"""),
            "/ISteamNews/GetNewsForApp/v2/" => StubHttp.Json("""{"appnews":{"appid":730,"newsitems":[{"gid":"5","title":"Patch <b>5</b>","url":"https://store.steampowered.com/news/5","contents":"[b]Fixes[/b]","date":1765000000}]}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    [Theory]
    [InlineData("wishlist")]
    [InlineData("playtime")]
    [InlineData("health")]
    public async Task Route_UnknownAccount_Returns404(string path)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/accounts/nobody/{path}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("wishlist")]
    [InlineData("playtime")]
    public async Task Route_StoppedAccountNeverRead_Returns409NotRunning(string path)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/accounts/bob/{path}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bob is not running", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Wishlist_ReadsOnceThenServesTheLastRead()
    {
        JsonElement first = await GetJsonAsync("/api/accounts/alice/wishlist");
        JsonElement second = await GetJsonAsync("/api/accounts/alice/wishlist");

        Assert.Equal(2, first.GetProperty("wishlistCount").GetInt32());
        JsonElement game = Assert.Single(first.GetProperty("onSale").EnumerateArray());
        Assert.Equal(10u, game.GetProperty("appId").GetUInt32());
        Assert.Equal(75, game.GetProperty("discountPercent").GetInt32());
        Assert.Equal("4.99€", game.GetProperty("finalPrice").GetString());
        Assert.Equal(first.GetProperty("readAt").GetString(), second.GetProperty("readAt").GetString());
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Wishlist_SteamSilent_Returns502()
    {
        _alice.StoreItems = null;

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts/alice/wishlist", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("Steam did not answer for the wishlist — try again later", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Wishlist_AfterAFailedRead_DoesNotAskSteamAgainRightAway()
    {
        _alice.StoreItems = null;

        using HttpResponseMessage first = await Host.Client.GetAsync(new Uri("/api/accounts/alice/wishlist", UriKind.Relative));
        using HttpResponseMessage second = await Host.Client.GetAsync(new Uri("/api/accounts/alice/wishlist", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadGateway, second.StatusCode);
        Assert.Equal("Steam did not answer for the wishlist — try again later", (await JsonOf(second)).GetProperty("error").GetString());
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Playtime_ListsGamesWithLastPlayedAndTwoWeeks()
    {
        JsonElement report = await GetJsonAsync("/api/accounts/alice/playtime");

        JsonElement game = Assert.Single(report.GetProperty("games").EnumerateArray());
        Assert.Equal("Counter-Strike 2", game.GetProperty("name").GetString());
        Assert.Equal(60, game.GetProperty("minutesTwoWeeks").GetInt64());
        Assert.Equal(600, game.GetProperty("minutesTotal").GetInt64());
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_765_000_000), game.GetProperty("lastPlayed").GetDateTimeOffset());
    }

    [Fact]
    public async Task Playtime_StoppedAfterARead_ServesTheLastRead()
    {
        await GetJsonAsync("/api/accounts/alice/playtime");
        _accounts.Live.Clear();

        JsonElement report = await GetJsonAsync("/api/accounts/alice/playtime");

        Assert.Equal(1, report.GetProperty("ownedCount").GetInt32());
    }

    [Fact]
    public async Task Playtime_SteamSilent_Returns502()
    {
        _alice.OwnedGames = null;

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts/alice/playtime", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }

    [Fact]
    public async Task Health_StoppedAccount_ReportsItsStateAndAnEmptyTimeline()
    {
        Host.Services.GetRequiredService<HealthTimeline>().Sample([("bob", ConnectionState.Disconnected)]);

        JsonElement health = await GetJsonAsync("/api/accounts/bob/health");

        Assert.Equal("Stopped", health.GetProperty("status").GetString());
        Assert.Equal("missing", health.GetProperty("tokenState").GetString());
        Assert.Equal(JsonValueKind.Null, health.GetProperty("lastClaimAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, health.GetProperty("lastInsightReadAt").ValueKind);
        Assert.Equal(0, health.GetProperty("reconnects").GetInt32());
        Assert.Equal(JsonValueKind.Array, health.GetProperty("segments").ValueKind);
    }

    [Fact]
    public async Task Health_AfterAWishlistRead_ReportsTheInsightRead()
    {
        JsonElement wishlist = await GetJsonAsync("/api/accounts/alice/wishlist");

        JsonElement health = await GetJsonAsync("/api/accounts/alice/health");

        Assert.Equal(wishlist.GetProperty("readAt").GetDateTimeOffset(), health.GetProperty("lastInsightReadAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task News_BeforeAnyRead_IsEmptyAndAnAppIs404()
    {
        JsonElement headlines = await GetJsonAsync("/api/news");
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/news/730", UriKind.Relative));

        Assert.Empty(headlines.EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("no news read for this game yet", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task News_AfterATick_ServesPlainTextItems()
    {
        await Host.Services.GetRequiredService<NewsWatcher>().TickAsync(CancellationToken.None);

        JsonElement headline = Assert.Single((await GetJsonAsync("/api/news")).EnumerateArray());
        JsonElement item = Assert.Single((await GetJsonAsync("/api/news/730")).GetProperty("items").EnumerateArray());

        Assert.Equal("5", headline.GetProperty("gid").GetString());
        Assert.Equal("Patch 5", item.GetProperty("title").GetString());
        Assert.Equal("Fixes", item.GetProperty("summary").GetString());
    }

    private async Task<JsonElement> GetJsonAsync(string path)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri(path, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOf(response);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
