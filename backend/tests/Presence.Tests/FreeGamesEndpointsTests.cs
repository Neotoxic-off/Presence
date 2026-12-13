using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Api;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The free-games page: list, manual sweep, auto-claim switch and the
/// one-click claim, on real Kestrel.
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
                """{"20":{"data":{"type":"game","name":"Twenty","price_overview":{"discount_percent":100},"package_groups":[{"subs":[{"packageid":200,"price_in_cents_with_discount":0}]}]}}}""")));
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
    public async Task ClaimAll_ClaimsOnEveryAccountRunningOrStopped(string? username)
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        Host.Accounts.Upsert(new AccountRecord { Username = "alice" });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob" });
        Host.Accounts.Upsert(new AccountRecord { Username = "carol" });
        _claimer.RunningUsernames = ["alice", "bob"];
        _claimer.Result = new FreeLicenseResult(true, [10u, 20u], "OK");

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest(username));
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["alice", "bob", "carol"], _claimer.Calls.Select(call => call.Username));
        Assert.Equal(
            ["alice", "bob", "carol"],
            body.GetProperty("accounts").EnumerateArray().Select(account => account.GetProperty("username").GetString()));
        Assert.Equal(
            "added 2 game(s) to carol",
            body.GetProperty("accounts")[2].GetProperty("result").GetProperty("message").GetString());
        Assert.False(body.TryGetProperty("notRunning", out _));
    }

    [Fact]
    public async Task ClaimAll_AStoppedAccountThatCannotLogOn_CarriesItsReasonAndTheOthersClaim()
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        Host.Accounts.Upsert(new AccountRecord { Username = "alice" });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob" });
        _claimer.Refusals["alice"] = "Refresh token expired — re-link the account with a QR code";
        _claimer.Result = new FreeLicenseResult(true, [10u, 20u], "OK");

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest(null));
        JsonElement alice = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accounts")[0].GetProperty("result");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["bob"], _claimer.Calls.Select(call => call.Username));
        Assert.False(alice.GetProperty("ok").GetBoolean());
        Assert.Equal("Refresh token expired — re-link the account with a QR code", alice.GetProperty("message").GetString());
    }

    [Fact]
    public async Task ClaimAll_WithNoAccount_Returns400()
    {
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest(null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("No account in Presence", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_claimer.Calls);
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
    public async Task List_AlsoAsksWhetherEachAccountOwnsTheBaseGameOfADlc()
    {
        await SweepOneDlcAsync();

        await Host.Client.GetFromJsonAsync<JsonElement>("/api/free-games");

        Assert.Equal([20u, 30u], _claimer.OwnedCalls[^1].AppIds);
    }

    [Fact]
    public async Task Claim_DlcWithoutItsBaseGame_Returns200AndNeverAsksSteam()
    {
        await SweepOneDlcAsync();
        _claimer.Owned = new Dictionary<string, IReadOnlyList<uint>> { ["alice"] = [] };

        HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Nothing added — Twenty DLC — needs the base game Thirty", body.GetProperty("message").GetString());
        Assert.Equal("[20]", body.GetProperty("needsBaseGame").GetRawText());
        Assert.Empty(_claimer.Calls);
    }

    private async Task SweepOneDlcAsync()
    {
        _http.Respond = Routes.By(
            (Search, Routes.Json("""{"results_html":"<a data-ds-appid=\"20\"></a>"}""")),
            ("appids=20", Routes.Json(
                """{"20":{"data":{"type":"dlc","name":"Twenty DLC","fullgame":{"appid":"30","name":"Thirty"},"price_overview":{"discount_percent":100},"package_groups":[{"subs":[{"packageid":200,"price_in_cents_with_discount":0}]}]}}}""")));
        await Host.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
    }

    [Fact]
    public async Task Claim_WithTheRealManagerAndAStoppedAccountWithoutToken_Returns400WithoutLoggingOn()
    {
        await using ApiHost real = await ApiHost.StartAsync(
            _http, services => services.AddSingleton<TimeProvider>(new InstantClock()));
        await real.Client.PostAsync(new Uri("/api/free-games/refresh", UriKind.RelativeOrAbsolute), null);
        real.Accounts.Upsert(new AccountRecord { Username = "alice" });

        HttpResponseMessage response = await real.Client.PostAsJsonAsync("/api/free-games/claim", new ClaimFreeGamesRequest("alice"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("No refresh token", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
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

        public IReadOnlyList<string> RunningUsernames { get; set; } = [];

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

        /// <summary>Accounts whose session cannot open, and why.</summary>
        public Dictionary<string, string> Refusals { get; } = [];

        public IReadOnlyList<uint>? KnownOwnedAmong(string username, IReadOnlyList<uint> appIds) => null;

        public IReadOnlyCollection<uint> RemovedByOwner(string username) => [];

        public int TakeLicenseRequests(string username, int wanted) => wanted;

        public async Task<FreeLicenseResult> WithClaimSessionAsync(
            string username,
            Func<Task<FreeLicenseResult>> claim,
            CancellationToken cancellationToken) =>
            Refusals.TryGetValue(username, out string? reason)
                ? new FreeLicenseResult(false, [], reason)
                : await claim();
    }
}
