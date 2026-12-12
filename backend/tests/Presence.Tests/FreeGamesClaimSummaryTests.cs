using Presence.Api;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>How a claim is sent to the account and how its outcome is worded.</summary>
public sealed class FreeGamesClaimSummaryTests
{
    [Fact]
    public async Task ClaimAsync_WithNoUsableAppId_ReturnsNothingToClaimWithoutAskingSteam()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "unused"));

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Promo(0, 5)]);

        Assert.Equal((false, "Nothing to claim"), (result.Ok, result.Message));
        Assert.Equal(0, claimer.Calls);
    }

    [Fact]
    public async Task ClaimAsync_AsksOncePerAppEvenWhenListedTwice()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added"));

        await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Promo(1, 501), Promo(1, 502)]);

        Assert.Equal([1u], claimer.LastAppIds);
        Assert.Equal(new Dictionary<uint, uint> { [1] = 501 }, claimer.LastPackages);
    }

    [Fact]
    public async Task ClaimAsync_LeavesStoreOnlyPromotionsOutOfTheRequest()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u, 3u], "Added", Ungranted: []));

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(
            claimer, "alice", [Promo(1, 501), Promo(2, null), new FreeGame(3, "F2P", true, "x")]);

        Assert.Equal([1u, 3u], claimer.LastAppIds);
        Assert.Equal([2u], result.StoreOnly);
        Assert.Contains("Game 2 — free-to-keep promotion with no free package listed", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClaimAsync_WithOnlyStoreOnlyPromotions_AsksSteamNothingAndPointsToTheStore()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "unused"));

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Promo(2, null)]);

        Assert.Equal(0, claimer.Calls);
        Assert.False(result.Ok);
        Assert.Equal([2u], result.StoreOnly);
        Assert.StartsWith("Nothing added — Game 2 — free-to-keep", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClaimAsync_WhenSteamWasNeverAsked_KeepsTheAccountReason()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(false, [], "Account is not logged on"));

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Promo(1, 501)]);

        Assert.Equal("Account is not logged on", result.Message);
    }

    [Fact]
    public void Summarize_NamesAtMostFiveStoreOnlyGames()
    {
        FreeGame[] games = [.. Enumerable.Range(1, 6).Select(id => Promo((uint)id, null))];

        FreeLicenseResult summary = FreeGamesEndpoints.Summarize(
            "alice", games, [1, 2, 3, 4, 5, 6], new FreeLicenseResult(false, [], "Nothing added"));

        Assert.StartsWith("Nothing added — Game 1, Game 2, Game 3, Game 4, Game 5 (+1) — free-to-keep", summary.Message, StringComparison.Ordinal);
        Assert.Equal([1u, 2u, 3u, 4u, 5u, 6u], summary.StoreOnly);
    }

    [Fact]
    public void Summarize_WhenEverythingWasGranted_KeepsTheGrantMessageOnly()
    {
        FreeLicenseResult summary = FreeGamesEndpoints.Summarize(
            "alice", [Promo(1, 501), Promo(2, 502)], [1, 2], new FreeLicenseResult(true, [1u, 2u], "Added 2 game(s)"));

        Assert.Equal("added 2 game(s) to alice", summary.Message);
    }

    [Fact]
    public void Summarize_WithPartialSuccess_ListsWhatWasAddedThenTheRest()
    {
        FreeLicenseResult summary = FreeGamesEndpoints.Summarize(
            "alice",
            [Promo(1, 501), new FreeGame(2, "F2P", true, "x")],
            [1, 2],
            new FreeLicenseResult(true, [1u], "Added 1 game(s)", Ungranted: [], AlreadyOwned: [2u]));

        Assert.Equal("added 1 game(s) to alice; F2P — already in alice's library", summary.Message);
    }

    [Fact]
    public void Summarize_WithNothingToExplain_KeepsSteamsMessage()
    {
        FreeLicenseResult summary = FreeGamesEndpoints.Summarize(
            "alice", [Promo(1, 501)], [1], new FreeLicenseResult(false, [], "Steam is down", Ungranted: []));

        Assert.Equal("Steam is down", summary.Message);
    }

    private static FreeGame Promo(uint appId, uint? packageId) => new(appId, $"Game {appId}", false, "x", packageId);

    private sealed class RecordingClaimer(FreeLicenseResult result) : IFreeLicenseClaimer
    {
        public int Calls { get; private set; }

        public IReadOnlyList<uint> LastAppIds { get; private set; } = [];

        public IReadOnlyDictionary<uint, uint>? LastPackages { get; private set; }

        public Task<FreeLicenseResult> RequestFreeLicensesAsync(
            string username,
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages = null)
        {
            Calls++;
            LastAppIds = appIds;
            LastPackages = freePackages;
            return Task.FromResult(result);
        }

        public Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages) =>
            Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<uint>>>(new Dictionary<string, IReadOnlyList<uint>>());
    }
}
