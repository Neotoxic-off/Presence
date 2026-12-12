using Presence.Notifications;
using Presence.Steam.Insights;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Background checks: the new sign-in alert (silent baseline, 6 h cadence,
/// remembered across restarts), the daily free Points Shop claim and the
/// borrowed-game warning at logon.
/// </summary>
public sealed class InsightsWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-insights-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeLiveAccounts _accounts = new();
    private readonly FakeLiveAccount _alice = new();
    private bool _autoClaim;

    public InsightsWatcherTests()
    {
        _accounts.Live["alice"] = _alice;
        _alice.Tokens = FakeLiveAccount.TokensOf(presence: 7, 7, 8);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task OnLogon_FirstCheck_RecordsTheBaselineSilently()
    {
        await NewWatcher().OnLogonAsync("alice");

        Assert.Empty(_alice.Events);
        Assert.Empty(_alice.Notifications);
        Assert.True(File.Exists(Path.Combine(_directory, "known-sessions.json")));
    }

    [Fact]
    public async Task Tick_NewDeviceAfterSixHours_AlertsInTheLogAndOnDiscord()
    {
        InsightsWatcher watcher = NewWatcher();
        await watcher.OnLogonAsync("alice");
        _alice.Tokens = FakeLiveAccount.TokensOf(presence: 7, 7, 8, 9);
        _clock.Advance(InsightsWatcher.SignInCheckInterval);

        await watcher.TickAsync();

        Assert.Equal([("warning", "New sign-in — Device 9 (Web browser)")], _alice.Events);
        Assert.Equal([("🔐 New sign-in", "New sign-in — Device 9 (Web browser)", DiscordNotifier.Orange)], _alice.Notifications);
    }

    [Fact]
    public async Task Tick_BeforeSixHours_DoesNotCheckAgain()
    {
        InsightsWatcher watcher = NewWatcher();
        await watcher.OnLogonAsync("alice");
        _clock.Advance(InsightsWatcher.SignInCheckInterval - TimeSpan.FromMinutes(1));

        await watcher.TickAsync();

        Assert.Equal(1, _alice.TokenReads);
    }

    [Fact]
    public async Task OnLogon_AfterARestart_DoesNotRealertKnownDevices()
    {
        await NewWatcher().OnLogonAsync("alice");

        await NewWatcher().OnLogonAsync("alice");

        Assert.Empty(_alice.Events);
    }

    [Fact]
    public async Task Tick_AutoClaimOn_ClaimsFreeItemsOnceADay()
    {
        _autoClaim = true;
        _alice.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Winter sticker")];
        InsightsWatcher watcher = NewWatcher();

        await watcher.TickAsync();
        _clock.Advance(InsightsWatcher.PointsClaimInterval - TimeSpan.FromMinutes(1));
        await watcher.TickAsync();

        Assert.Equal([1u], _alice.Redeemed);
        Assert.Contains(("success", "Free Points Shop item claimed — Winter sticker"), _alice.Events);
        Assert.Equal(("🎁 Free Points Shop item", "Winter sticker", DiscordNotifier.Green), Assert.Single(_alice.Notifications));
    }

    [Fact]
    public async Task Tick_AutoClaimOff_ClaimsNothing()
    {
        _alice.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Winter sticker")];

        await NewWatcher().TickAsync();

        Assert.Empty(_alice.Redeemed);
    }

    [Fact]
    public async Task OnLogon_IdlingABorrowedGame_WarnsOnce()
    {
        _alice.Membership = FamilySharingTests.Membership(FamilySharingTests.Group("Home"));
        _alice.Library = FamilySharingTests.Library((730, FamilySharingTests.Lender));

        await NewWatcher().OnLogonAsync("alice");

        Assert.Equal([("warning", "Game 730 is borrowed from the family — idling it blocks the owner")], _alice.Events);
    }

    [Fact]
    public async Task OnLogon_AccountNotLoggedOn_DoesNothing()
    {
        await NewWatcher().OnLogonAsync("bob");

        Assert.Equal(0, _alice.TokenReads);
    }

    private InsightsWatcher NewWatcher() => new(
        _accounts,
        new KnownSignInStore(Path.Combine(_directory, "known-sessions.json"), Logger.None),
        () => _autoClaim,
        _clock,
        Logger.None);
}
