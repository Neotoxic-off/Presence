using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Api;
using Presence.Steam;
using Presence.Steam.Insights;
using SteamKit2;
using Xunit;
using static Presence.Tests.StoreItems;

namespace Presence.Tests;

/// <summary>The account page's store routes on a real host, with Steam replaced by fakes.</summary>
public sealed class StoreEndpointsTests : IAsyncLifetime
{
    private readonly FakeStoreSessions _stores = new();
    private readonly FakeStoreSession _aliceStore = new();
    private readonly FakeLiveAccounts _live = new();
    private readonly FakeLiveAccount _alice = new();
    private readonly GrantingClaimer _claimer = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    private StoreLedger Ledger => Host.Services.GetRequiredService<StoreLedger>();

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync(replaceServices: services =>
        {
            services.AddSingleton<IStoreSessions>(_stores);
            services.AddSingleton<ILiveAccounts>(_live);
            services.AddSingleton<IFreeLicenseClaimer>(_claimer);
        });
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 730 });
        _stores.Stores["alice"] = _aliceStore;
        _live.Live["alice"] = _alice;
        Ledger.RecordClaimed("alice", [10, 20], appId => appId == 10 ? "Ten" : null);
        Ledger.RecordClaimed("bob", [10], _ => "Ten");
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    [Theory]
    [InlineData("GET", "store")]
    [InlineData("POST", "free-dlc")]
    [InlineData("POST", "claimed-licenses/remove")]
    public async Task Route_UnknownAccount_Returns404(string method, string path)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), $"/api/accounts/nobody/{path}")
        {
            Content = method == "POST" ? JsonContent.Create(new RemoveLicensesRequest([10])) : null,
        };

        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Store_OfALiveAccount_ReadsAndKeepsItsCountry()
    {
        JsonElement body = await Host.Client.GetFromJsonAsync<JsonElement>("/api/accounts/alice/store");

        Assert.Equal("FR", body.GetProperty("country").GetString());
        Assert.True(body.GetProperty("live").GetBoolean());
        Assert.Equal([10u, 20u], body.GetProperty("claimed").EnumerateArray().Select(license => license.GetProperty("appId").GetUInt32()));
        Assert.Equal(40, body.GetProperty("freeDlc").GetProperty("budgetLeft").GetInt32());
        Assert.Equal("FR", Ledger.Get("alice").Country);
    }

    [Fact]
    public async Task Store_OfAStoppedAccount_ShowsWhatIsKnown()
    {
        Ledger.SetCountry("bob", "DE");

        JsonElement body = await Host.Client.GetFromJsonAsync<JsonElement>("/api/accounts/bob/store");

        Assert.Equal(("DE", false), (body.GetProperty("country").GetString(), body.GetProperty("live").GetBoolean()));
    }

    [Fact]
    public async Task FreeDlc_ClaimsTheFreeDlcOfOwnedGames()
    {
        _aliceStore.Owned = [1];
        _aliceStore.Dlc = [DlcEntry(100, 1)];
        _aliceStore.Items = [Dlc(100, "Hundred", parent: 1)];

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/accounts/alice/free-dlc", UriKind.Relative), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([100u], (await response.Content.ReadFromJsonAsync<FreeLicenseResult>())?.Granted);
    }

    [Fact]
    public async Task FreeDlc_WhenItCannotClaim_Returns400WithTheReason()
    {
        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/accounts/bob/free-dlc", UriKind.Relative), null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Account is not logged on", await ErrorOf(response));
    }

    [Theory]
    [InlineData(new uint[0], "pick between 1 and 50 licenses to remove")]
    [InlineData(new uint[] { 0 }, "pick between 1 and 50 licenses to remove")]
    [InlineData(new uint[] { 10, 30 }, "Presence did not add app 30: only licenses it claimed can be removed")]
    public async Task Remove_AnInvalidSelection_Returns400AndRemovesNothing(uint[] appIds, string error)
    {
        using HttpResponseMessage response = await RemoveAsync("alice", appIds);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, await ErrorOf(response));
        Assert.Empty(_aliceStore.Cancelled);
    }

    [Fact]
    public async Task Remove_MoreThanFifty_Returns400()
    {
        using HttpResponseMessage response = await RemoveAsync("alice", [.. Enumerable.Range(1, 51).Select(id => (uint)id)]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Remove_ForAStoppedAccount_IsAConflict()
    {
        using HttpResponseMessage response = await RemoveAsync("bob", [10]);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bob is not running — start it to remove licenses", await ErrorOf(response));
    }

    [Fact]
    public async Task Remove_RemovesTheClaimedLicensesMarksThemRemovedAndReports()
    {
        _aliceStore.CancelAnswers[20] = EResult.AccessDenied;

        using HttpResponseMessage response = await RemoveAsync("alice", [10, 20]);
        RemoveLicensesResult? result = await response.Content.ReadFromJsonAsync<RemoveLicensesResult>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([10u], result?.Removed);
        Assert.Equal("Removed 1 license(s); 1 not removed", result?.Message);
        Assert.Equal([10u, 20u], _aliceStore.Cancelled);
        Assert.Equal([20u], Ledger.Get("alice").Claimed.Select(license => license.AppId));
        Assert.Equal([10u], Ledger.Get("alice").Removed);
        Assert.Equal(
            [("info", "License removed — Ten"), ("warning", "License not removed — App 20 — Steam refused it (AccessDenied)")],
            _alice.Events);
        Assert.Equal("Licenses removed", Assert.Single(_alice.Notifications).Title);
    }

    [Fact]
    public async Task Remove_WhenSteamRemovesNothing_Returns502()
    {
        _aliceStore.CancelAnswers[10] = EResult.Timeout;

        using HttpResponseMessage response = await RemoveAsync("alice", [10]);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("Nothing removed — Steam did not answer in time", await ErrorOf(response));
        Assert.Empty(_alice.Notifications);
    }

    private Task<HttpResponseMessage> RemoveAsync(string username, uint[] appIds) =>
        Host.Client.PostAsJsonAsync($"/api/accounts/{username}/claimed-licenses/remove", new RemoveLicensesRequest(appIds));

    private static async Task<string?> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();
}
