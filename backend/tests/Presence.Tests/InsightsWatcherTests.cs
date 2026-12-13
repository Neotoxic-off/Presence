using Presence.Accounts;
using Presence.Notifications;
using Presence.Steam.Insights;
using Serilog.Core;
using SteamKit2.Internal;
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
        Assert.Equal(
            [("New sign-in", $"A new device signed in to this account. Not you? [Revoke it]({AccountSecurity.DevicesUrl}).", DiscordNotifier.Orange)],
            _alice.Notifications);
        Assert.Equal([("Device", "Device 9"), ("Type", "Web browser")], Assert.Single(_alice.NotificationFields));
        Assert.Equal([AccountSecurity.DevicesUrl], _alice.NotificationUrls);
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
    public async Task Tick_ClaimsFreeItemsOnceADayInOneNotification()
    {
        _alice.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Winter sticker"), FakeLiveAccount.ShopItem(2, 0, "Snow frame")];
        InsightsWatcher watcher = NewWatcher();

        await watcher.TickAsync();
        _clock.Advance(InsightsWatcher.PointsClaimInterval - TimeSpan.FromMinutes(1));
        await watcher.TickAsync();

        Assert.Equal([1u, 2u], _alice.Redeemed);
        Assert.Equal([("success", "Free Points Shop items claimed — Winter sticker, Snow frame")], _alice.Events);
        Assert.Equal(
            ("2 free Points Shop items", "**Winter sticker** and **Snow frame** claimed for free.", DiscordNotifier.Green),
            Assert.Single(_alice.Notifications));
    }

    [Fact]
    public async Task Tick_NextDay_DoesNotNotifyTheSameItemAgain()
    {
        _alice.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Winter sticker")];
        InsightsWatcher watcher = NewWatcher();
        await watcher.TickAsync();
        _clock.Advance(InsightsWatcher.PointsClaimInterval);

        await watcher.TickAsync();

        Assert.Equal([1u], _alice.Redeemed);
        Assert.Single(_alice.Notifications);
    }

    [Fact]
    public async Task Tick_ItemAlreadyOwned_IsNotNotified()
    {
        _alice.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Auto Collect")];
        _alice.RedeemResult = SteamKit2.EResult.DuplicateRequest;

        await NewWatcher().TickAsync();

        Assert.Empty(_alice.Events);
        Assert.Empty(_alice.Notifications);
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
    public async Task OnLogon_FirstCredentialReading_RecordsTheBaselineSilently()
    {
        _alice.CredentialTimes = Times(password: 1_700_000_000);

        await NewWatcher().OnLogonAsync("alice");

        Assert.Empty(_alice.Notifications);
        Assert.True(File.Exists(Path.Combine(_directory, "credential-changes.json")));
    }

    [Fact]
    public async Task Tick_PasswordChangedAfterSixHours_NotifiesOnceWithWhen()
    {
        _alice.CredentialTimes = Times(password: 1_700_000_000);
        InsightsWatcher watcher = NewWatcher();
        await watcher.OnLogonAsync("alice");
        _alice.CredentialTimes = Times(password: 1_800_000_000);
        _clock.Advance(InsightsWatcher.SignInCheckInterval);

        await watcher.TickAsync();
        _clock.Advance(InsightsWatcher.SignInCheckInterval);
        await watcher.TickAsync();

        Assert.Equal([("Password changed", CredentialChanges.Description, DiscordNotifier.Orange)], _alice.Notifications);
        Assert.Equal([("Password changed", "<t:1800000000:R>")], Assert.Single(_alice.NotificationFields));
        Assert.Equal([CredentialChanges.RecoveryUrl], _alice.NotificationUrls);
        Assert.Equal([("warning", "Password changed on Steam — not you? Recover the account")], _alice.Events);
    }

    [Fact]
    public async Task OnLogon_AfterARestartWithNoChange_StaysSilent()
    {
        _alice.CredentialTimes = Times(password: 1_700_000_000, email: 1_600_000_000);
        await NewWatcher().OnLogonAsync("alice");

        await NewWatcher().OnLogonAsync("alice");

        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task OnLogon_AfterARestartWithTwoChanges_SendsOneNotificationNewestFirst()
    {
        _alice.CredentialTimes = Times(password: 1_700_000_000);
        await NewWatcher().OnLogonAsync("alice");
        _alice.CredentialTimes = Times(password: 1_700_000_000, email: 1_750_000_000, reset: 1_760_000_000);

        await NewWatcher().OnLogonAsync("alice");

        Assert.Equal("Sign-in details changed", Assert.Single(_alice.Notifications).Title);
        Assert.Equal(
            [("Password reset", "<t:1760000000:R>"), ("Email changed", "<t:1750000000:R>")],
            Assert.Single(_alice.NotificationFields));
    }

    [Fact]
    public async Task Tick_BeforeSixHours_DoesNotReadTheCredentialsAgain()
    {
        _alice.CredentialTimes = Times(password: 1_700_000_000);
        InsightsWatcher watcher = NewWatcher();
        await watcher.OnLogonAsync("alice");
        _alice.CredentialTimes = Times(password: 1_800_000_000);
        _clock.Advance(InsightsWatcher.SignInCheckInterval - TimeSpan.FromMinutes(1));

        await watcher.TickAsync();

        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task OnLogon_SteamSilentOnCredentials_StoresNothing()
    {
        _alice.CredentialTimes = null;

        await NewWatcher().OnLogonAsync("alice");

        Assert.False(File.Exists(Path.Combine(_directory, "credential-changes.json")));
    }

    [Fact]
    public async Task OnLogon_AccountNotLoggedOn_DoesNothing()
    {
        await NewWatcher().OnLogonAsync("bob");

        Assert.Equal(0, _alice.TokenReads);
    }

    private InsightsWatcher NewWatcher() => new(
        _accounts,
        new AccountIdStore(Path.Combine(_directory, "known-sessions.json"), Logger.None),
        new PointsShop(new AccountIdStore(Path.Combine(_directory, "points-owned.json"), Logger.None), _clock),
        new PerAccountStore<CredentialTimes>(Path.Combine(_directory, "credential-changes.json"), Logger.None),
        _clock,
        Logger.None);

    private static CCredentials_LastCredentialChangeTime_Response Times(uint password, uint email = 0, uint reset = 0) => new()
    {
        timestamp_last_password_change = password,
        timestamp_last_email_change = email,
        timestamp_last_password_reset = reset,
    };
}
