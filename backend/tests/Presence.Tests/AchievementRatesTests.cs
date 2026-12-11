using System.Net;
using Presence.Steam;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Global unlock rates come from a keyless Steam endpoint, cached 12 h; a
/// failed refresh keeps the previous numbers rather than blanking the list.
/// </summary>
public sealed class AchievementRatesTests
{
    private const uint AppId = 440;
    private const string Rates =
        """{"achievementpercentages":{"achievements":[{"name":"ACH_WIN","percent":12.5},{"name":"","percent":3}]}}""";

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);

    private readonly ManualClock _clock = new();
    private readonly StubHttp _http = new(_ => StubHttp.Json(Rates));

    private AchievementRates NewRates() => new(_http, _clock, Logger.None);

    [Fact]
    public async Task GetAsync_OnSuccess_MapsNamedAchievementsToTheirPercent()
    {
        IReadOnlyDictionary<string, double> rates = await NewRates().GetAsync(AppId, CancellationToken.None);

        Assert.Equal(new Dictionary<string, double> { ["ACH_WIN"] = 12.5 }, rates);
        Assert.EndsWith("gameid=440", Assert.Single(_http.Requests).Uri?.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"achievementpercentages":{}}""")]
    [InlineData("""{"achievementpercentages":{"achievements":[]}}""")]
    public async Task GetAsync_BodyWithoutAchievements_ReturnsEmpty(string body)
    {
        _http.Respond = _ => StubHttp.Json(body);

        Assert.Empty(await NewRates().GetAsync(AppId, CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.OK, "{not json")]
    public async Task GetAsync_WhenSteamFailsWithNothingCached_ReturnsEmpty(HttpStatusCode status, string body)
    {
        _http.Respond = _ => StubHttp.Json(body, status);

        Assert.Empty(await NewRates().GetAsync(AppId, CancellationToken.None));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(43_199, 1)]
    [InlineData(43_200, 2)]
    public async Task GetAsync_SecondCall_RefetchesOnlyOnceTheTwelveHourLifetimeIsReached(int secondsLater, int expectedRequests)
    {
        AchievementRates rates = NewRates();
        await rates.GetAsync(AppId, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(secondsLater));

        await rates.GetAsync(AppId, CancellationToken.None);

        Assert.Equal(expectedRequests, _http.Requests.Count);
    }

    [Fact]
    public async Task GetAsync_FailedRefreshAfterExpiry_KeepsThePreviousRatesAndRetriesNextTime()
    {
        AchievementRates rates = NewRates();
        await rates.GetAsync(AppId, CancellationToken.None);
        _clock.Advance(CacheLifetime);
        _http.Respond = _ => StubHttp.Json("", HttpStatusCode.InternalServerError);

        IReadOnlyDictionary<string, double> kept = await rates.GetAsync(AppId, CancellationToken.None);
        await rates.GetAsync(AppId, CancellationToken.None);

        Assert.Equal(12.5, kept["ACH_WIN"]);
        Assert.Equal(3, _http.Requests.Count);
    }

    [Fact]
    public async Task GetAsync_EachApp_HasItsOwnCacheEntry()
    {
        AchievementRates rates = NewRates();

        await rates.GetAsync(AppId, CancellationToken.None);
        await rates.GetAsync(AppId + 1, CancellationToken.None);

        Assert.Equal(2, _http.Requests.Count);
    }
}
