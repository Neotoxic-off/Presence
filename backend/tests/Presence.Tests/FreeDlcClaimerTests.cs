using Presence.Steam;
using Serilog.Core;
using SteamKit2;
using Xunit;
using static Presence.Tests.StoreItems;

namespace Presence.Tests;

/// <summary>Free DLC of the owned games: which ones, within the hourly budget, through the verified claim.</summary>
public sealed class FreeDlcClaimerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-dlc-").FullName;
    private readonly ManualClock _clock = new();
    private readonly GrantingClaimer _claimer = new();
    private readonly FakeStoreSessions _stores = new();
    private readonly FakeStoreSession _alice = new() { Owned = [1, 2] };
    private readonly StoreLedger _ledger;
    private readonly FreeDlcClaimer _freeDlc;

    public FreeDlcClaimerTests()
    {
        _ledger = new StoreLedger(Path.Combine(_directory, "ledger.json"), _clock, Logger.None);
        _freeDlc = new FreeDlcClaimer(_claimer, _stores, _ledger, new LicenseBudget(_clock), _clock, Logger.None);
        _stores.Stores["alice"] = _alice;
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Candidates_KeepsReleasedFreeDlcNotOwnedNorRefused()
    {
        IReadOnlyList<uint> candidates = FreeDlcSelection.Candidates(
            [
                DlcEntry(10, 1),
                DlcEntry(11, 1, free: false, discount: 100),
                DlcEntry(12, 1, free: false, discount: 50),
                DlcEntry(13, 1, comingSoon: true),
                DlcEntry(14, 1),
                DlcEntry(15, 1),
                DlcEntry(10, 2),
            ],
            new HashSet<uint> { 14 },
            new HashSet<uint> { 15 });

        Assert.Equal([10u, 11u], candidates);
    }

    [Fact]
    public void Confirm_KeepsOnlyDlcTheStoreSaysAreFree()
    {
        IReadOnlyList<FreeDlc> confirmed = FreeDlcSelection.Confirm(
            [Dlc(10, "Ten", parent: 1, package: 100), Dlc(11, "Paid", parent: 1, isFree: false), Game(12, "Game", isFree: true)],
            ManualClock.Start);

        Assert.Equal([new FreeDlc(10, "Ten", 1, 100)], confirmed);
    }

    [Fact]
    public async Task ClaimAsync_RequestsTheFreeDlcOfOwnedGamesWithTheirPackages()
    {
        _alice.Dlc = [DlcEntry(10, 1), DlcEntry(20, 2), DlcEntry(30, 3)];
        _alice.Items = [Dlc(10, "Ten", parent: 1, package: 100), Dlc(20, "Twenty", parent: 2)];

        FreeLicenseResult result = await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        (string username, uint[] appIds, IReadOnlyDictionary<uint, uint>? packages) = Assert.Single(_claimer.Requests);
        Assert.Equal("alice", username);
        Assert.Equal([10u, 20u], appIds);
        Assert.Equal(new Dictionary<uint, uint> { [10] = 100 }, packages);
        Assert.Equal([10u, 20u], result.Granted);
        Assert.Equal(["Ten", "Twenty"], _ledger.Get("alice").Claimed.Select(license => license.Name).Order());
        Assert.Equal("FR", _ledger.Get("alice").Country);
        Assert.Equal([[1u, 2u]], _alice.DlcCalls);
    }

    [Fact]
    public async Task ClaimAsync_SendsThirtyAnHourLeavingTenForFreeGamesAndResumesTheRestTheNextHour()
    {
        OwnFreeDlc(50);

        FreeLicenseResult first = await _freeDlc.ClaimAsync("alice", CancellationToken.None);
        FreeLicenseResult blocked = await _freeDlc.ClaimAsync("alice", CancellationToken.None);
        int leftForFreeGames = _freeDlc.Status("alice").BudgetLeft;
        _clock.Advance(TimeSpan.FromHours(1));
        FreeLicenseResult second = await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        Assert.Equal(30, first.Granted.Count);
        Assert.EndsWith("20 more free DLC go out with next hour's budget", first.Message, StringComparison.Ordinal);
        Assert.False(blocked.Ok);
        Assert.StartsWith("20 free DLC wait", blocked.Message, StringComparison.Ordinal);
        Assert.Equal(FreeDlcClaimer.ReservedForFreeGames, leftForFreeGames);
        Assert.Equal(20, second.Granted.Count);
        Assert.Equal(new FreeDlcStatus(0, 20, 40, null, ManualClock.Start.ToString("O")), _freeDlc.Status("alice"));
    }

    [Fact]
    public async Task ClaimAsync_WithNothingLeft_DoesNotLookUpAgainBeforeTheRescanDelay()
    {
        OwnFreeDlc(1);
        await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        FreeLicenseResult again = await _freeDlc.ClaimAsync("alice", CancellationToken.None);
        _clock.Advance(FreeDlcClaimer.RescanAfter);
        await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        Assert.Equal((true, "No free DLC left for this account's games"), (again.Ok, again.Message));
        Assert.Equal(2, _alice.DlcCalls.Count);
    }

    [Theory]
    [InlineData(EResult.AccessDenied)]
    [InlineData(EResult.RegionLocked)]
    public async Task ClaimAsync_ADlcSteamRefuses_IsNotAskedForAgain(EResult refusal)
    {
        OwnFreeDlc(2);
        _claimer.Refused[1001] = FreeLicenseOutcome.Describe(refusal, "FR");
        await _freeDlc.ClaimAsync("alice", CancellationToken.None);
        _clock.Advance(FreeDlcClaimer.RescanAfter);

        await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        Assert.Equal([1000u], _claimer.Requests[1].AppIds);
    }

    [Theory]
    [InlineData("rate limited by Steam, retry in a minute")]
    [InlineData("Steam did not answer in time")]
    [InlineData(VerifiedLicenseClaimer.NotInLibraryReason)]
    public async Task ClaimAsync_ADlcThatFailedForNow_StaysPendingAndIsAskedForAgain(string reason)
    {
        OwnFreeDlc(2);
        _claimer.Refused[1001] = reason;
        await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        int pending = _freeDlc.Status("alice").Pending;
        await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        Assert.Equal(1, pending);
        Assert.Equal([1001u], _claimer.Requests[1].AppIds);
    }

    [Fact]
    public async Task ClaimAsync_ADlcOwnedThroughItsPackage_IsNeitherPendingNorRequested()
    {
        OwnFreeDlc(2);
        _claimer.Owned = new Dictionary<string, IReadOnlyList<uint>> { ["alice"] = [1000] };

        await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        Assert.Equal([1001u], Assert.Single(_claimer.Requests).AppIds);
        Assert.Equal(LicenseBudget.PerHour - 1, _freeDlc.Status("alice").BudgetLeft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADlcTheOwnerRemoved_IsNeverClaimedAgain(bool hourlyPass)
    {
        OwnFreeDlc(2);
        _claimer.RunningUsernames = ["alice"];
        await _freeDlc.ClaimAsync("alice", CancellationToken.None);
        _claimer.Owned = new Dictionary<string, IReadOnlyList<uint>> { ["alice"] = [1001] };
        _ledger.MarkRemoved("alice", [1000]);
        _clock.Advance(FreeDlcClaimer.RescanAfter);

        await (hourlyPass ? _freeDlc.ClaimRunningAsync(CancellationToken.None) : _freeDlc.ClaimAsync("alice", CancellationToken.None));

        Assert.Single(_claimer.Requests);
        Assert.Equal(0, _freeDlc.Status("alice").Pending);
    }

    [Theory]
    [InlineData("owned", "Steam did not answer the DLC lookup — try again later")]
    [InlineData("dlc", "Steam did not answer the DLC lookup — try again later")]
    [InlineData("items", "Steam did not answer the DLC lookup — try again later")]
    [InlineData("store", "Account is not logged on")]
    public async Task ClaimAsync_WhenSteamIsSilent_SaysSoAndRequestsNothing(string silent, string expected)
    {
        OwnFreeDlc(1);
        _ = silent switch
        {
            "owned" => _alice.Owned = null,
            "dlc" => _alice.Dlc = null,
            "items" => _alice.Items = null,
            _ => (object?)_stores.Stores.Remove("alice"),
        };

        FreeLicenseResult result = await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        Assert.Equal((false, expected), (result.Ok, result.Message));
        Assert.Empty(_claimer.Requests);
    }

    [Fact]
    public async Task ClaimAsync_AStoppedAccountThatCannotLogOn_CarriesTheReason()
    {
        _claimer.LogonFailure = "token expired";

        FreeLicenseResult result = await _freeDlc.ClaimAsync("alice", CancellationToken.None);

        Assert.Equal("token expired", result.Message);
    }

    [Fact]
    public async Task ClaimRunningAsync_PassesOnRunningAccountsWithBudgetLeft()
    {
        OwnFreeDlc(1);
        _stores.Stores["bob"] = new FakeStoreSession { Owned = [] };
        _claimer.RunningUsernames = ["alice", "bob"];

        await _freeDlc.ClaimRunningAsync(CancellationToken.None);

        Assert.Equal(["alice"], _claimer.Requests.Select(request => request.Username));
    }

    [Fact]
    public async Task RunAsync_WaitsAnHourThenPassesOnlyWhileEnabled()
    {
        InstantClock clock = new();
        FreeDlcClaimer freeDlc = new(_claimer, _stores, _ledger, new LicenseBudget(clock), clock, Logger.None);
        OwnFreeDlc(1);
        _claimer.RunningUsernames = ["alice"];
        using CancellationTokenSource stop = new();
        clock.StopAt(FreeDlcClaimer.Interval, occurrence: 3, stop);
        int checks = 0;

        await freeDlc.RunAsync(() => ++checks == 2, stop.Token);

        Assert.Equal(2, checks);
        Assert.Single(_claimer.Requests);
    }

    /// <summary>Alice owns game 1, whose <paramref name="count"/> DLC 1000… are free.</summary>
    private void OwnFreeDlc(int count)
    {
        uint[] ids = [.. Enumerable.Range(1000, count).Select(id => (uint)id)];
        _alice.Owned = [1];
        _alice.Dlc = [.. ids.Select(id => DlcEntry(id, 1))];
        _alice.Items = [.. ids.Select(id => Dlc(id, $"D{id}", parent: 1))];
    }
}
