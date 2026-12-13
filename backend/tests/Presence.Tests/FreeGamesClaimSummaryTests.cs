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

    // The account's worker is what notifies "Free license not added": a DLC
    // that never reaches it can neither fail nor be reported.
    [Fact]
    public async Task ClaimAsync_DlcWithoutItsBaseGame_IsSkippedWithoutAskingSteam()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [2u], "Added", Ungranted: [])) { Owned = Owns([]) };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Dlc(1, 100), Promo(2, 502)]);

        Assert.Equal([2u], claimer.LastAppIds);
        Assert.Equal([1u, 2u, 100u], Assert.Single(claimer.OwnedCalls));
        Assert.Equal([1u], result.NeedsBaseGame);
        Assert.Equal("added 1 game(s) to alice; Game 1 — needs the base game Base 100", result.Message);
    }

    [Fact]
    public async Task ClaimAsync_WithOnlyDlcMissingTheirBaseGame_IsNotAFailure()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "unused")) { Owned = Owns([]) };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Dlc(1, 100)]);

        Assert.Equal(0, claimer.Calls);
        Assert.True(result.Ok);
        Assert.Equal([1u], result.NeedsBaseGame);
        Assert.Equal("Nothing added — Game 1 — needs the base game Base 100", result.Message);
    }

    [Fact]
    public async Task ClaimAsync_EveryAutoClaimCycle_NeverAsksSteamForADlcMissingItsBaseGame()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "unused")) { Owned = Owns([]) };
        FreeGame[] games = [Dlc(1, 100)];

        await FreeGamesEndpoints.ClaimAsync(claimer, "alice", games);
        await FreeGamesEndpoints.ClaimAsync(claimer, "alice", games);

        Assert.Equal(0, claimer.Calls);
    }

    [Fact]
    public async Task ClaimAsync_DlcWhoseBaseGameIsOwned_IsRequested()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: [])) { Owned = Owns([100u]) };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Dlc(1, 100)]);

        Assert.Equal([1u], claimer.LastAppIds);
        Assert.Equal([], result.NeedsBaseGame);
    }

    [Fact]
    public async Task ClaimAsync_LibraryThatCouldNotBeRead_StillRequestsTheDlc()
    {
        // Only bob's library was read: alice's ownership is unknown, not "nothing".
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: []))
        {
            Owned = new Dictionary<string, IReadOnlyList<uint>> { ["bob"] = [] },
        };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Dlc(1, 100)]);

        Assert.Equal([1u], claimer.LastAppIds);
        Assert.Equal([], result.NeedsBaseGame);
    }

    [Fact]
    public async Task ClaimAsync_AccountWithNoLibraryToCheck_StillRequestsTheDlc()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(false, [], "Account is not running — start it first"));

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Dlc(1, 100)]);

        Assert.Equal([1u], claimer.LastAppIds);
        Assert.Equal("Account is not running — start it first", result.Message);
    }

    [Fact]
    public void Summarize_DlcWithAnUnnamedBaseGame_NamesItsAppId()
    {
        FreeLicenseResult summary = FreeGamesEndpoints.Summarize(
            "alice",
            [Dlc(1, 100) with { BaseName = null }],
            [],
            new FreeLicenseResult(true, [], "Nothing to claim", Ungranted: [], NeedsBaseGame: [1u]));

        Assert.Equal("Nothing added — Game 1 — needs the base game app 100", summary.Message);
    }

    [Fact]
    public async Task ClaimOnAccounts_ClaimsEachAccountInTurnThroughItsSession()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: []));

        IReadOnlyList<AccountClaimResult> claims =
            await FreeGamesEndpoints.ClaimOnAccountsAsync(claimer, ["alice", "bob"], [Promo(1, 501)], CancellationToken.None);

        Assert.Equal(["alice", "bob"], claimer.SessionUsernames);
        Assert.Equal(["alice", "bob"], claimer.ClaimedUsernames);
        Assert.Equal(
            ["added 1 game(s) to alice", "added 1 game(s) to bob"],
            claims.Select(claim => claim.Result.Message));
    }

    [Fact]
    public async Task ClaimOnAccounts_AnAccountThatCannotLogOn_GetsItsReasonAndTheNextStillClaims()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: []))
        {
            Refusals = new Dictionary<string, string> { ["bob"] = "Steam refused the logon: AccessDenied" },
        };

        IReadOnlyList<AccountClaimResult> claims =
            await FreeGamesEndpoints.ClaimOnAccountsAsync(claimer, ["alice", "bob", "carol"], [Promo(1, 501)], CancellationToken.None);

        Assert.Equal(["alice", "carol"], claimer.ClaimedUsernames);
        Assert.Equal(
            [(true, "added 1 game(s) to alice"), (false, "Steam refused the logon: AccessDenied"), (true, "added 1 game(s) to carol")],
            claims.Select(claim => (claim.Result.Ok, claim.Result.Message)));
    }

    [Theory]
    [InlineData(new uint[] { 1 }, false, "Nothing added — Game 1 — already in bob's library")]
    [InlineData(new uint[0], true, "added 1 game(s) to bob")]
    public async Task ClaimOnAccounts_StoppedAccount_IsLoggedOnOnlyWhenItsLastReadLibraryLeavesAGame(
        uint[] lastLibrary, bool loggedOn, string message)
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: []))
        {
            Known = new Dictionary<string, uint[]> { ["bob"] = lastLibrary },
        };

        IReadOnlyList<AccountClaimResult> claims =
            await FreeGamesEndpoints.ClaimOnAccountsAsync(claimer, ["bob"], [Promo(1, 501)], CancellationToken.None);

        Assert.Equal(loggedOn, claimer.SessionUsernames.Count == 1);
        Assert.Equal((true, message), (claims[0].Result.Ok, claims[0].Result.Message));
    }

    [Fact]
    public async Task ClaimOnAccounts_StoppedAccountKnownToLackTheBaseGame_IsNotLoggedOnForTheDlc()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "unused"))
        {
            Known = new Dictionary<string, uint[]> { ["bob"] = [] },
        };

        IReadOnlyList<AccountClaimResult> claims =
            await FreeGamesEndpoints.ClaimOnAccountsAsync(claimer, ["bob"], [Dlc(1, 100)], CancellationToken.None);

        Assert.Empty(claimer.SessionUsernames);
        Assert.Equal([1u], claims[0].Result.NeedsBaseGame);
    }

    [Fact]
    public async Task ClaimOnAccounts_RunningAccount_ClaimsLiveEvenWithAKnownLibrary()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "Added"))
        {
            RunningUsernames = ["alice"],
            Known = new Dictionary<string, uint[]> { ["alice"] = [1] },
        };

        await FreeGamesEndpoints.ClaimOnAccountsAsync(claimer, ["alice"], [Promo(1, 501)], CancellationToken.None);

        Assert.Equal(["alice"], claimer.SessionUsernames);
    }

    [Fact]
    public async Task ClaimOnAccounts_WhenCancelled_ClaimsNothing()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "unused"));

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => FreeGamesEndpoints.ClaimOnAccountsAsync(claimer, ["alice"], [Promo(1, 501)], new CancellationToken(true)));
        Assert.Empty(claimer.SessionUsernames);
    }

    [Fact]
    public async Task AutoClaim_StoppedAccount_IsLoggedOnOnlyWhenTheListGainsAGame()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "Added")) { RunningUsernames = ["alice"] };
        AutoClaimOffers offers = new();

        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["alice", "bob"], offers, [Promo(1, 501)], CancellationToken.None);
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["alice", "bob"], offers, [Promo(1, 501)], CancellationToken.None);
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["alice", "bob"], offers, [Promo(1, 501), Promo(2, 502)], CancellationToken.None);

        Assert.Equal(["alice", "bob", "alice", "alice", "bob"], claimer.SessionUsernames);
    }

    [Fact]
    public async Task AutoClaim_StoppedAccountThatCouldNotLogOn_IsRetriedAtTheNextSweep()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "Added"))
        {
            Refusals = new Dictionary<string, string> { ["bob"] = "Steam did not log the account on within 30 s" },
        };
        AutoClaimOffers offers = new();

        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, [Promo(1, 501)], CancellationToken.None);
        claimer.Refusals.Clear();
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, [Promo(1, 501)], CancellationToken.None);
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, [Promo(1, 501)], CancellationToken.None);

        Assert.Equal(["bob", "bob"], claimer.SessionUsernames);
    }

    [Fact]
    public async Task AutoClaim_ListGainingOnlyAStoreOnlyPromotion_LeavesTheStoppedAccountAlone()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "Added"));
        AutoClaimOffers offers = new();

        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, [Promo(1, 501)], CancellationToken.None);
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, [Promo(1, 501), Promo(2, null)], CancellationToken.None);

        Assert.Equal(["bob"], claimer.SessionUsernames);
    }

    [Fact]
    public async Task AutoClaim_AccountOfferedWhileRunning_IsNotLoggedOnAgainOnceStopped()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "Added")) { RunningUsernames = ["alice"] };
        AutoClaimOffers offers = new();

        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["alice"], offers, [Promo(1, 501)], CancellationToken.None);
        claimer.RunningUsernames = [];
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["ALICE"], offers, [Promo(1, 501)], CancellationToken.None);

        Assert.Equal(["alice"], claimer.SessionUsernames);
    }

    [Fact]
    public async Task ClaimAsync_NeverRequestsAGameTheOwnerRemoved()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [2u], "Added", Ungranted: []))
        {
            Removed = new Dictionary<string, uint[]> { ["alice"] = [1] },
        };

        await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Promo(1, 501), Promo(2, 502)]);

        Assert.Equal([2u], claimer.LastAppIds);
    }

    [Fact]
    public async Task AutoClaim_ListHoldingOnlyAGameTheOwnerRemoved_LeavesTheStoppedAccountAlone()
    {
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "Added"))
        {
            Removed = new Dictionary<string, uint[]> { ["bob"] = [1] },
        };

        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], new AutoClaimOffers(), [Promo(1, 501)], CancellationToken.None);

        Assert.Empty(claimer.SessionUsernames);
    }

    [Fact]
    public async Task ClaimAsync_SpendsTheSharedHourlyBudgetOnlyOnGamesNotOwnedAndDefersTheRest()
    {
        LicenseBudget budget = new(new ManualClock());
        budget.Take("alice", LicenseBudget.PerHour - 1);
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: []))
        {
            Budget = budget,
            Owned = Owns([3]),
        };

        await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Promo(1, 501), Promo(2, 502), Promo(3, 503)]);

        Assert.Equal([1u, 3u], claimer.LastAppIds);
        Assert.Equal(0, budget.Remaining("alice"));
    }

    [Fact]
    public async Task AutoClaim_AGameDeferredByTheBudgetOnAStoppedAccount_IsRetriedAtTheNextSweep()
    {
        ManualClock clock = new();
        LicenseBudget budget = new(clock);
        budget.Take("bob", LicenseBudget.PerHour - 1);
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: [])) { Budget = budget };
        AutoClaimOffers offers = new();
        FreeGame[] games = [Promo(1, 501), Promo(2, 502)];

        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, games, CancellationToken.None);
        clock.Advance(TimeSpan.FromHours(1));
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, games, CancellationToken.None);
        await FreeGamesEndpoints.AutoClaimAsync(claimer, ["bob"], offers, games, CancellationToken.None);

        Assert.Equal(["bob", "bob"], claimer.SessionUsernames);
        Assert.Equal([1u, 2u], claimer.LastAppIds);
    }

    [Fact]
    public async Task ClaimAsync_WithTheHourlyBudgetUsedUp_AsksNothingAndSaysWhy()
    {
        LicenseBudget budget = new(new ManualClock());
        budget.Take("alice", LicenseBudget.PerHour);
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added")) { Budget = budget };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAsync(claimer, "alice", [Promo(1, 501)]);

        Assert.Equal(0, claimer.Calls);
        Assert.Equal((false, "This hour's 40 license requests are used — the free games go out next hour"), (result.Ok, result.Message));
    }

    [Fact]
    public async Task ClaimAppsAsync_SpendsTheBudgetOnlyOnAppsNotOwnedAndDefersTheRest()
    {
        LicenseBudget budget = new(new ManualClock());
        budget.Take("alice", LicenseBudget.PerHour - 1);
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added", Ungranted: []))
        {
            Budget = budget,
            Owned = Owns([3]),
            RunningUsernames = ["alice"],
        };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAppsAsync(claimer, "alice", [1, 2, 3], NoPackages);

        Assert.Equal([1u, 3u], claimer.LastAppIds);
        Assert.Equal(0, budget.Remaining("alice"));
        Assert.Equal("Added; 1 more go out with next hour's license budget", result.Message);
        Assert.Equal([2u], result.Waiting);
    }

    [Fact]
    public async Task ClaimAppsAsync_OfOwnedAppsOnly_SpendsNoBudget()
    {
        LicenseBudget budget = new(new ManualClock());
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [], "Nothing new", Ungranted: []))
        {
            Budget = budget,
            Owned = Owns([1, 2]),
            RunningUsernames = ["alice"],
        };

        await FreeGamesEndpoints.ClaimAppsAsync(claimer, "alice", [1, 2], NoPackages);

        Assert.Equal(LicenseBudget.PerHour, budget.Remaining("alice"));
    }

    [Fact]
    public async Task ClaimAppsAsync_WithTheHourlyBudgetUsedUp_AsksNothingAndSaysWhy()
    {
        LicenseBudget budget = new(new ManualClock());
        budget.Take("alice", LicenseBudget.PerHour);
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added")) { Budget = budget, RunningUsernames = ["alice"] };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAppsAsync(claimer, "alice", [1], NoPackages);

        Assert.Equal(0, claimer.Calls);
        Assert.Equal((false, "This hour's 40 license requests are used — the free games go out next hour"), (result.Ok, result.Message));
    }

    [Fact]
    public async Task ClaimAppsAsync_OnAStoppedAccount_AsksNothingAndSpendsNoBudget()
    {
        LicenseBudget budget = new(new ManualClock());
        RecordingClaimer claimer = new(new FreeLicenseResult(true, [1u], "Added")) { Budget = budget };

        FreeLicenseResult result = await FreeGamesEndpoints.ClaimAppsAsync(claimer, "alice", [1], NoPackages);

        Assert.Equal((0, LicenseBudget.PerHour), (claimer.Calls, budget.Remaining("alice")));
        Assert.Equal("Account is not running — start it first", result.Message);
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

    private static FreeGame Dlc(uint appId, uint baseAppId) =>
        Promo(appId, appId + 500) with { BaseAppId = baseAppId, BaseName = $"Base {baseAppId}" };

    private static readonly Dictionary<uint, uint> NoPackages = [];

    private static Dictionary<string, IReadOnlyList<uint>> Owns(uint[] appIds) => new() { ["alice"] = appIds };

    private sealed class RecordingClaimer(FreeLicenseResult result) : IFreeLicenseClaimer
    {
        public IReadOnlyDictionary<string, IReadOnlyList<uint>> Owned { get; init; } =
            new Dictionary<string, IReadOnlyList<uint>>();

        public List<IReadOnlyList<uint>> OwnedCalls { get; } = [];

        public IReadOnlyList<string> RunningUsernames { get; set; } = [];

        /// <summary>Last read library of each account; an account missing here is unknown.</summary>
        public Dictionary<string, uint[]> Known { get; init; } = [];

        /// <summary>Accounts whose session cannot open, and why.</summary>
        public Dictionary<string, string> Refusals { get; init; } = [];

        public List<string> SessionUsernames { get; } = [];

        public List<string> ClaimedUsernames { get; } = [];

        public int Calls { get; private set; }

        public IReadOnlyList<uint> LastAppIds { get; private set; } = [];

        public IReadOnlyDictionary<uint, uint>? LastPackages { get; private set; }

        public Task<FreeLicenseResult> RequestFreeLicensesAsync(
            string username,
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages = null)
        {
            Calls++;
            ClaimedUsernames.Add(username);
            LastAppIds = appIds;
            LastPackages = freePackages;
            return Task.FromResult(result);
        }

        public Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages)
        {
            OwnedCalls.Add(appIds);
            return Task.FromResult(Owned);
        }

        public IReadOnlyList<uint>? KnownOwnedAmong(string username, IReadOnlyList<uint> appIds) =>
            Known.TryGetValue(username, out uint[]? owned) ? [.. appIds.Where(owned.Contains)] : null;

        public async Task<FreeLicenseResult> WithClaimSessionAsync(
            string username,
            Func<Task<FreeLicenseResult>> claim,
            CancellationToken cancellationToken)
        {
            SessionUsernames.Add(username);

            return Refusals.TryGetValue(username, out string? reason)
                ? new FreeLicenseResult(false, [], reason)
                : await claim();
        }

        /// <summary>Apps each account's owner removed after Presence added them.</summary>
        public Dictionary<string, uint[]> Removed { get; init; } = [];

        /// <summary>The accounts' shared hourly budget; null = unlimited.</summary>
        public LicenseBudget? Budget { get; init; }

        public IReadOnlyCollection<uint> RemovedByOwner(string username) => Removed.GetValueOrDefault(username) ?? [];

        public int TakeLicenseRequests(string username, int wanted) => Budget?.Take(username, wanted) ?? wanted;
    }
}
