using System.Net;
using System.Text;
using Presence.Steam;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The access token is renewed five minutes before it expires (an hour after
/// minting when its expiry cannot be read), and only a login redirect counts
/// as signed out.
/// </summary>
public sealed class SteamWebSessionRenewalTests
{
    private static readonly Uri StoreUrl = new("https://store.steampowered.com/account/");

    private readonly ManualClock _clock = new();
    private readonly StubHttp _http = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
    private int _mints;

    private SteamWebSession NewSession(string token) =>
        new(_ =>
        {
            _mints++;
            return Task.FromResult<string?>(token);
        }, new HttpClient(_http.CreateHandler()), _clock);

    private static string Jwt(DateTimeOffset expiresAt)
    {
        static string Encode(string json) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        return $"{Encode("""{"alg":"none"}""")}.{Encode($$"""{"exp":{{expiresAt.ToUnixTimeSeconds()}}}""")}.sig";
    }

    [Theory]
    [InlineData(299, 1)]
    [InlineData(300, 2)]
    public async Task GetAsync_TokenWithExpiry_RenewsFiveMinutesBeforeIt(int secondsLater, int expectedMints)
    {
        SteamWebSession session = NewSession($"7656||{Jwt(ManualClock.Start.AddMinutes(10))}");
        await session.GetAsync(StoreUrl, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(secondsLater));

        await session.GetAsync(StoreUrl, CancellationToken.None);

        Assert.Equal(expectedMints, _mints);
    }

    [Theory]
    [InlineData(3299, 1)]
    [InlineData(3300, 2)]
    public async Task GetAsync_TokenWithoutSeparatorOrExpiry_RenewsAfterFiftyFiveMinutes(int secondsLater, int expectedMints)
    {
        SteamWebSession session = NewSession("opaque-token");
        await session.GetAsync(StoreUrl, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(secondsLater));

        await session.GetAsync(StoreUrl, CancellationToken.None);

        Assert.Equal(expectedMints, _mints);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://store.steampowered.com/account/history/")]
    public async Task GetAsync_RedirectNotToTheLoginPage_IsReturnedAsIs(string? location)
    {
        _http.Respond = _ =>
        {
            HttpResponseMessage redirect = new(HttpStatusCode.Found) { Content = new StringContent("") };
            redirect.Headers.Location = location is null ? null : new Uri(location);
            return redirect;
        };

        SteamWebResponse? response = await NewSession("opaque-token").GetAsync(StoreUrl, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Found, response?.Status);
        Assert.Equal(1, _mints);
    }

    [Fact]
    public async Task GetAsync_WithTheSharedClientAndNoToken_ReturnsNullWithoutSending()
    {
        SteamWebSession session = new(_ => Task.FromResult<string?>(null));

        Assert.Null(await session.GetAsync(StoreUrl, CancellationToken.None));
    }

    [Theory]
    [InlineData(EPurchaseResultDetail.DoesNotOwnRequiredApp, "needs a base game the account does not own")]
    [InlineData(EPurchaseResultDetail.InvalidPackage, "the store says this package cannot be claimed")]
    [InlineData(EPurchaseResultDetail.NoDetail, "the store refused it (NoDetail)")]
    public void DescribeUnconfirmed_PurchaseResultDetail_NamesTheReason(EPurchaseResultDetail detail, string expected)
    {
        SteamWebResponse response = new(HttpStatusCode.OK, $$"""{"purchaseresultdetail":{{(int)detail}}}""");

        Assert.Equal(expected, StoreFreeLicense.DescribeUnconfirmed(response));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "", "the store is unavailable right now, retry later")]
    [InlineData(HttpStatusCode.BadGateway, "", "the store is unavailable right now, retry later")]
    [InlineData(HttpStatusCode.InternalServerError, """{"purchaseresultdetail":9}""", "already on the account")]
    [InlineData(HttpStatusCode.OK, """{"error":""}""", "the store accepted it but the license has not shown up yet — check the library in a minute")]
    [InlineData(HttpStatusCode.OK, """{"purchaseresultdetail":99999999999}""", "the store accepted it but the license has not shown up yet — check the library in a minute")]
    public void DescribeUnconfirmed_OtherAnswers_ExplainThemselves(HttpStatusCode status, string body, string expected)
    {
        Assert.Equal(expected, StoreFreeLicense.DescribeUnconfirmed(new SteamWebResponse(status, body)));
    }

    [Fact]
    public void DescribeUnconfirmed_LongStoreError_IsCutAt120Characters()
    {
        string error = new('x', 200);

        string described = StoreFreeLicense.DescribeUnconfirmed(
            new SteamWebResponse(HttpStatusCode.OK, $$"""{"error":"{{error}}"}"""));

        Assert.Equal($"the store refused it: {new string('x', 120)}", described);
    }

    [Fact]
    public void UrlFor_Package_PointsAtTheStoreFreeLicenseForm()
    {
        Assert.Equal("https://store.steampowered.com/freelicense/addfreelicense/5001", StoreFreeLicense.UrlFor(5001).ToString());
    }
}
