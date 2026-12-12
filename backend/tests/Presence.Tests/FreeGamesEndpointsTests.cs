using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Api;
using Presence.FreeGames;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The free-games page: list, manual sweep, auto-claim switch and the
/// one-click claim, plus the other-stores alerts, on real Kestrel.
/// </summary>
public sealed class FreeGamesEndpointsTests : IAsyncLifetime
{
    private const string Search = "search/results";

    private readonly StubHttp _http = new();
    private readonly FakeClaimer _claimer = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _http.Respond = Routes.By(
            (Search, Routes.Json("""{"results_html":"<a data-ds-appid=\"10\"></a><a data-ds-appid=\"20\"></a>"}""")),
            ("appids=10", Routes.Json("""{"10":{"data":{"type":"game","name":"Ten","is_free":true}}}""")),
            ("appids=20", Routes.Json(
                """{"20":{"data":{"type":"game","name":"Twenty","price_overview":{"discount_percent":100},"package_groups":[{"subs":[{"packageid":200,"price_in_cents_with_discount":0}]}]}}}""")),
            ("freeGamesPromotions", Routes.Json(Fixtures.Read("epic-current.json"))));
        _host = await ApiHost.StartAsync(_http, services =>
        {
            services.AddSingleton<TimeProvider>(new InstantClock());
            services.AddSingleton<IFreeLicenseClaimer>(_claimer);
        });
    }

    public async Task DisposeAsync() => await Host.DisposeAsync();

    [Fact]
    public async Task List_BeforeAnySweep_IsEmpty()
    {
        JsonElement body = await Host.Client.GetFromJsonAsync<JsonElement>("/api/free-games");

        Assert.Equal("""{"games":[],"lastRefresh":null,"autoClaim":false,"owned":{}}""", body.GetRawText());
        Assert.Empty(_claimer.OwnedCalls);
    }

    [Fact]
    public async Task Refresh_SweepsSteamAndTheListShowsTheResult()
    {
        HttpResponseMessage refreshed = await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        FreeGamesResponse? listed = await Host.Client.GetFromJsonAsync<FreeGamesResponse>("/api/free-games");

        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal([10u, 20u], listed?.Games.Select(game => game.AppId));
        Assert.NotNull(listed?.LastRefresh);
    }

    [Fact]
    public async Task List_SaysWhichGamesEachRunningAccountAlreadyOwns()
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        _claimer.Owned = new Dictionary<string, IReadOnlyList<uint>> { ["Alice"] = [10u] };

        JsonElement body = await Host.Client.GetFromJsonAsync<JsonElement>("/api/free-games");

        Assert.Equal("""{"Alice":[10]}""", body.GetProperty("owned").GetRawText());
        (uint[] appIds, IReadOnlyDictionary<uint, uint>? packages) = _claimer.OwnedCalls[^1];
        Assert.Equal([10u, 20u], appIds);
        Assert.Equal(new Dictionary<uint, uint> { [20] = 200 }, packages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoClaim_SwitchesAndReportsTheNewState(bool enabled)
    {
        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/auto-claim", new AutoClaimRequest(enabled));
        FreeGamesResponse? listed = await Host.Client.GetFromJsonAsync<FreeGamesResponse>("/api/free-games");

        Assert.Equal(enabled, (await response.Content.ReadFromJsonAsync<FreeGamesResponse>())?.AutoClaim);
        Assert.Equal(enabled, listed?.AutoClaim);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Claim_WithoutAUsername_Returns400(string? username)
    {
        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest(username));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("username is required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Claim_WhenNothingIsFree_Returns400()
    {
        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("nothing free to claim right now", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_claimer.Calls);
    }

    [Fact]
    public async Task Claim_AsksTheAccountForEveryFreeGameWithItsStorePackage()
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        _claimer.Result = new FreeLicenseResult(true, [10u, 20u], "OK");

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));
        FreeLicenseResult? result = await response.Content.ReadFromJsonAsync<FreeLicenseResult>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("added 2 game(s) to alice", result?.Message);
        (string username, uint[] appIds, IReadOnlyDictionary<uint, uint>? packages) = Assert.Single(_claimer.Calls);
        Assert.Equal("alice", username);
        Assert.Equal([10u, 20u], appIds);
        Assert.Equal(new Dictionary<uint, uint> { [20] = 200 }, packages);
    }

    [Fact]
    public async Task Claim_WhenTheAccountIsNotRunning_Returns400WithTheReason()
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        _claimer.Result = new FreeLicenseResult(false, [], "Account is not running — start it first");

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("start it first", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Claim_WhenSteamGrantsNothing_ExplainsEachGame()
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        _claimer.Result = new FreeLicenseResult(false, [], "Nothing added", Ungranted: [20u], Reasons: new Dictionary<uint, string> { [20] = "promotion ended" }, AlreadyOwned: [10u]);

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Nothing added — Twenty — promotion ended; Ten — already in alice's library", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Claim_WhenEverythingIsAlreadyOwned_Returns200WithTheGamesInTheLibrary()
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        _claimer.Result = new FreeLicenseResult(true, [], "Nothing added", Ungranted: [], AlreadyOwned: [10u, 20u]);

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Nothing added — Ten, Twenty — already in alice's library", body.GetProperty("message").GetString());
        Assert.Equal("[10,20]", body.GetProperty("alreadyOwned").GetRawText());
    }

    [Fact]
    public async Task Claim_WithTheRealManagerAndNoRunningAccount_Returns400()
    {
        await using ApiHost real = await ApiHost.StartAsync(
            _http, services => services.AddSingleton<TimeProvider>(new InstantClock()));
        await real.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);

        HttpResponseMessage response = await real.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Account is not running", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OtherStores_ListsWhatTheWatcherFound()
    {
        await Host.Services.GetRequiredService<OtherStoresFreeGamesWatcher>().RefreshAsync(CancellationToken.None);

        StoreGiveaway[]? giveaways = await Host.Client.GetFromJsonAsync<StoreGiveaway[]>("/api/free-games/other");

        Assert.Contains("Skull and Bones Deluxe Edition", giveaways?.Select(giveaway => giveaway.Title) ?? []);
    }

    [Fact]
    public async Task OtherStores_BeforeAnyCheck_IsEmpty()
    {
        StoreGiveaway[]? giveaways = await Host.Client.GetFromJsonAsync<StoreGiveaway[]>("/api/free-games/other");

        Assert.NotNull(giveaways);
        Assert.Empty(giveaways);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task AutoClaimOnLogon_WhenOffOrNothingIsFree_ClaimsNothing(bool autoClaim, bool swept)
    {
        FreeGamesWatcher watcher = Host.Services.GetRequiredService<FreeGamesWatcher>();
        watcher.SetAutoClaim(autoClaim);
        if (swept)
        {
            await watcher.RefreshAsync(CancellationToken.None);
        }

        FreeLicenseResult? result = await FreeGamesEndpoints.AutoClaimOnLogonAsync(watcher, _claimer, "alice");

        Assert.Null(result);
        Assert.Empty(_claimer.Calls);
    }

    [Fact]
    public async Task AutoClaimOnLogon_WhenOn_ClaimsEveryListedGameOnThatAccount()
    {
        FreeGamesWatcher watcher = Host.Services.GetRequiredService<FreeGamesWatcher>();
        watcher.SetAutoClaim(true);
        await watcher.RefreshAsync(CancellationToken.None);
        _claimer.Result = new FreeLicenseResult(true, [10u, 20u], "Added");

        FreeLicenseResult? result = await FreeGamesEndpoints.AutoClaimOnLogonAsync(watcher, _claimer, "alice");

        Assert.Equal([10u, 20u], result?.Granted);
        (string username, uint[] appIds, IReadOnlyDictionary<uint, uint>? packages) = Assert.Single(_claimer.Calls);
        Assert.Equal("alice", username);
        Assert.Equal([10u, 20u], appIds);
        Assert.Equal(new Dictionary<uint, uint> { [20] = 200 }, packages);
    }

    private sealed class FakeClaimer : IFreeLicenseClaimer
    {
        public FreeLicenseResult Result { get; set; } = new(false, [], "unset");

        public List<(string Username, uint[] AppIds, IReadOnlyDictionary<uint, uint>? Packages)> Calls { get; } = [];

        public IReadOnlyDictionary<string, IReadOnlyList<uint>> Owned { get; set; } = new Dictionary<string, IReadOnlyList<uint>>();

        public List<(uint[] AppIds, IReadOnlyDictionary<uint, uint>? Packages)> OwnedCalls { get; } = [];

        public Task<FreeLicenseResult> RequestFreeLicensesAsync(
            string username,
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages = null)
        {
            Calls.Add((username, [.. appIds], freePackages));
            return Task.FromResult(Result);
        }

        public Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages)
        {
            OwnedCalls.Add(([.. appIds], freePackages));
            return Task.FromResult(Owned);
        }
    }
}
