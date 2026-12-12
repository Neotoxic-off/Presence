using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Steam.Insights;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The security, Points Shop, inventory and family routes on a real host,
/// with the live Steam session replaced by <see cref="FakeLiveAccount"/>.
/// </summary>
public sealed class InsightsEndpointsTests : IAsyncLifetime
{
    private readonly FakeLiveAccounts _accounts = new();
    private readonly FakeLiveAccount _alice = new();
    private readonly StubHttp _http = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public static TheoryData<string, string> Routes => new()
    {
        { "GET", "security" },
        { "POST", "security/sessions/5/revoke" },
        { "GET", "points" },
        { "POST", "points/claim" },
        { "GET", "inventory" },
        { "GET", "family" },
    };

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync(_http, services => services.AddSingleton<ILiveAccounts>(_accounts));
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 730 });
        _accounts.Live["alice"] = _alice;
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Route_UnknownAccount_Returns404(string method, string path)
    {
        using HttpResponseMessage response = await SendAsync(method, $"nobody/{path}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Route_StoppedAccount_Returns409NotRunning(string method, string path)
    {
        using HttpResponseMessage response = await SendAsync(method, $"bob/{path}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bob is not running", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("security")]
    [InlineData("points")]
    [InlineData("inventory")]
    [InlineData("family")]
    public async Task Route_OfAnAccountNamedLink_ReachesThatAccount(string path)
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "link", AppId = 730 });

        using HttpResponseMessage response = await SendAsync("GET", $"link/{path}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("link is not running", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Security_ListsSessionsAndMarksPresenceOwn()
    {
        _alice.Tokens = FakeLiveAccount.TokensOf(presence: 7, 7, 8);
        _alice.SteamGuard = new CCredentials_GetSteamGuardDetails_Response { is_steamguard_enabled = true, is_twofactor_enabled = true };

        using HttpResponseMessage response = await SendAsync("GET", "alice/security");

        JsonElement body = await JsonOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("mobile", body.GetProperty("steamGuard").GetString());
        Assert.Equal(
            [("7", "Device 7", "Web browser", true), ("8", "Device 8", "Web browser", false)],
            body.GetProperty("sessions").EnumerateArray()
                .Select(session => (
                    session.GetProperty("id").GetString(),
                    session.GetProperty("deviceName").GetString(),
                    session.GetProperty("platform").GetString(),
                    session.GetProperty("isPresence").GetBoolean()))
                .OrderBy(session => session.Item1, StringComparer.Ordinal)
                .ToList());
    }

    [Fact]
    public async Task Security_SteamSilent_Returns502()
    {
        using HttpResponseMessage response = await SendAsync("GET", "alice/security");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }

    [Fact]
    public async Task Revoke_PresenceOwnSession_Returns400AndRevokesNothing()
    {
        _alice.Tokens = FakeLiveAccount.TokensOf(presence: 7, 7, 8);

        using HttpResponseMessage response = await SendAsync("POST", "alice/security/sessions/7/revoke");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("cut Presence off", (await JsonOf(response)).GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Empty(_alice.Revoked);
    }

    [Fact]
    public async Task Revoke_UnknownSession_Returns404()
    {
        _alice.Tokens = FakeLiveAccount.TokensOf(presence: 7, 7, 8);

        using HttpResponseMessage response = await SendAsync("POST", "alice/security/sessions/9/revoke");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_alice.Revoked);
    }

    [Fact]
    public async Task Revoke_AnotherSession_Returns204AndRevokesIt()
    {
        _alice.Tokens = FakeLiveAccount.TokensOf(presence: 7, 7, 8);

        using HttpResponseMessage response = await SendAsync("POST", "alice/security/sessions/8/revoke");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([8UL], _alice.Revoked);
    }

    [Fact]
    public async Task Points_ReturnsBalanceAndOnlyFreeItems()
    {
        _alice.PointsBalance = 1234;
        _alice.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Free sticker"), FakeLiveAccount.ShopItem(2, 500, "Paid sticker")];

        using HttpResponseMessage response = await SendAsync("GET", "alice/points");

        JsonElement body = await JsonOf(response);
        JsonElement item = Assert.Single(body.GetProperty("freeItems").EnumerateArray());
        Assert.Equal(1234, body.GetProperty("balance").GetInt64());
        Assert.Equal(
            (1u, "Free sticker", "Sticker", "https://cdn.akamai.steamstatic.com/steamcommunity/public/images/items/2000001/1.png"),
            (item.GetProperty("defid").GetUInt32(),
                item.GetProperty("name").GetString(),
                item.GetProperty("type").GetString(),
                item.GetProperty("imageUrl").GetString()));
    }

    [Fact]
    public async Task PointsClaim_RedeemsTheFreeItems()
    {
        _alice.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Free sticker"), FakeLiveAccount.ShopItem(2, 500, "Paid sticker")];

        using HttpResponseMessage response = await SendAsync("POST", "alice/points/claim");

        JsonElement body = await JsonOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Free sticker"], body.GetProperty("claimed").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal("Claimed 1 free item(s)", body.GetProperty("message").GetString());
        Assert.Equal([1u], _alice.Redeemed);
    }

    [Fact]
    public async Task Inventory_CountsItemsAndValuesThemInTheWalletCurrency()
    {
        _alice.WalletCurrency = "USD";
        _alice.InventoryPages.Add(InventoryValuationTests.Page(
            (InventoryValuationTests.Card("Card A"), 2),
            (InventoryValuationTests.Gems(), 450)));
        _http.Respond = _ => StubHttp.Json("""{"success":true,"lowest_price":"$0.07","median_price":"$0.06"}""");

        using HttpResponseMessage response = await SendAsync("GET", "alice/inventory");

        JsonElement body = await JsonOf(response);
        JsonElement value = body.GetProperty("estimatedValue");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((2, 450), (body.GetProperty("cards").GetInt64(), body.GetProperty("gems").GetInt64()));
        Assert.Equal(
            (14, "USD", 2, 2),
            (value.GetProperty("amountCents").GetInt64(),
                value.GetProperty("currency").GetString(),
                value.GetProperty("pricedItems").GetInt64(),
                value.GetProperty("totalItems").GetInt64()));
        Assert.Contains("currency=1&", Assert.Single(_http.Requests).Uri?.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Family_ListsMembersAndBorrowedIdledApps()
    {
        _alice.Membership = FamilySharingTests.Membership(group: FamilySharingTests.Group("Home"));
        _alice.Library = FamilySharingTests.Library((730, FamilySharingTests.Lender));

        using HttpResponseMessage response = await SendAsync("GET", "alice/family");

        JsonElement body = await JsonOf(response);
        JsonElement borrowed = Assert.Single(body.GetProperty("borrowedIdledApps").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            (true, "Home", 2, 1),
            (body.GetProperty("inFamily").GetBoolean(),
                body.GetProperty("name").GetString(),
                body.GetProperty("members").GetArrayLength(),
                body.GetProperty("sharedAppCount").GetInt32()));
        Assert.Equal(
            (730u, FamilySharingTests.Lender.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            (borrowed.GetProperty("appId").GetUInt32(), borrowed.GetProperty("ownerSteamId").GetString()));
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string path)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri($"/api/accounts/{path}", UriKind.Relative));
        return await Host.Client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();
}
