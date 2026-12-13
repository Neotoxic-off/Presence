using Presence.Accounts;
using Presence.Steam;
using Presence.Steam.Progress;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

public sealed class FamilyHoldsTests
{
    private const ulong OtherMember = 76561198000000003;

    private readonly ManualClock _clock = new();
    private readonly FakeProgressAccount _account = new();
    private readonly FamilyHolds _holds;

    public FamilyHoldsTests()
    {
        _holds = new FamilyHolds(_clock);
        _account.FakeLive.IdledAppIds = [730, 570];
        _account.FakeLive.Membership = FamilySharingTests.Membership(group: FamilySharingTests.Group("Home"));
        _account.FakeLive.Library = FamilySharingTests.Library((730, FamilySharingTests.Lender));
    }

    [Theory]
    [InlineData(730u, FamilySharingTests.Lender, true)]
    [InlineData(730u, OtherMember, true)]
    [InlineData(730u, FakeLiveAccount.Self, false)]
    [InlineData(440u, FamilySharingTests.Lender, false)]
    public void ContestedApps_IsAnIdledAppSomeoneElsePlays(uint appId, ulong member, bool contested)
    {
        HashSet<uint> apps = FamilyHolds.ContestedApps([730, 570], [new FamilyPlay(appId, member)], FakeLiveAccount.Self);

        Assert.Equal(contested, apps.Contains(appId));
    }

    [Fact]
    public async Task CheckAsync_OwnerPlaysTheBorrowedGame_StopsIdlingIt()
    {
        _account.FamilyRunningApps = [new FamilyPlay(730, FamilySharingTests.Lender)];

        await _holds.CheckAsync(_account);

        Assert.Equal([730u], Assert.Single(_account.Holds));
        Assert.Equal(("warning", FamilyHolds.PausedMessage("Game 730")), Assert.Single(_account.FakeLive.Events));
    }

    [Fact]
    public async Task CheckAsync_OwnerStops_ResumesIdling()
    {
        _account.FamilyRunningApps = [new FamilyPlay(730, FamilySharingTests.Lender)];
        await _holds.CheckAsync(_account);

        _account.FamilyRunningApps = [];
        await _holds.CheckAsync(_account);

        Assert.Empty(_account.Holds[^1]);
        Assert.Equal(("info", FamilyHolds.ResumedMessage("Game 730")), _account.FakeLive.Events[^1]);
    }

    [Fact]
    public async Task CheckAsync_MemberPlaysAnOwnedIdledGame_HoldsNothing()
    {
        _account.FamilyRunningApps = [new FamilyPlay(570, OtherMember)];

        await _holds.CheckAsync(_account);

        Assert.Empty(_account.Holds);
        Assert.Empty(_account.FakeLive.Events);
    }

    [Fact]
    public async Task CheckAsync_NoPushYet_HoldsNothingAndAsksSteamNothing()
    {
        _account.FakeLive.Membership = null;

        await _holds.CheckAsync(_account);

        Assert.Empty(_account.Holds);
    }

    [Fact]
    public async Task CheckAsync_SteamSilentOnTheFamily_KeepsTheCurrentHolds()
    {
        _account.FamilyRunningApps = [new FamilyPlay(730, FamilySharingTests.Lender)];
        _account.FakeLive.Membership = null;

        await _holds.CheckAsync(_account);

        Assert.Empty(_account.Holds);
    }

    [Fact]
    public async Task CheckAsync_SamePushTwice_AppliesTheHoldOnceAndReadsTheFamilyOnce()
    {
        _account.FamilyRunningApps = [new FamilyPlay(730, FamilySharingTests.Lender)];

        await _holds.CheckAsync(_account);
        _account.FakeLive.Membership = null;
        _clock.Now += FamilyHolds.BorrowedCacheTtl - TimeSpan.FromSeconds(1);
        await _holds.CheckAsync(_account);

        Assert.Single(_account.Holds);
    }

    [Fact]
    public async Task CheckAsync_WorkerRestartedWithoutTheHold_AppliesItAgain()
    {
        _account.FamilyRunningApps = [new FamilyPlay(730, FamilySharingTests.Lender)];
        await _holds.CheckAsync(_account);

        _account.HoldFamilyApps(new HashSet<uint>());
        await _holds.CheckAsync(_account);

        Assert.Equal([730u], _account.HeldFamilyApps);
    }

    [Fact]
    public async Task CheckAsync_BorrowedCacheExpired_ReadsTheFamilyAgain()
    {
        _account.FamilyRunningApps = [new FamilyPlay(730, FamilySharingTests.Lender)];
        await _holds.CheckAsync(_account);

        _account.HoldFamilyApps(new HashSet<uint>());
        _account.FakeLive.Library = FamilySharingTests.Library();
        _clock.Now += FamilyHolds.BorrowedCacheTtl;
        await _holds.CheckAsync(_account);

        Assert.Equal(2, _account.Holds.Count);
        Assert.Empty(_account.HeldFamilyApps);
    }

    [Fact]
    public void Announcer_HeldApp_IsLeftOutUntilReleased()
    {
        RecordingAnnouncer inner = new([730, 570]);
        FamilyHoldAnnouncer announcer = new(inner);

        announcer.Hold(new HashSet<uint> { 730 });
        announcer.SetApps([730, 570, 440]);
        announcer.Hold(new HashSet<uint>());

        Assert.Equal([[570u], [570u, 440u], [730u, 570u, 440u]], inner.Sets);
        Assert.Equal([730u, 570u, 440u], announcer.AppIds);
        Assert.Empty(announcer.Held);
    }

    [Fact]
    public void Announcer_Unheld_LeavesOutHeldApps()
    {
        FamilyHoldAnnouncer announcer = new(new RecordingAnnouncer([730, 570]));

        announcer.Hold(new HashSet<uint> { 730 });

        Assert.Equal([570u, 440u], announcer.Unheld([730, 570, 440]));
    }

    [Fact]
    public void Announcer_ForwardsEverythingElse()
    {
        RecordingAnnouncer inner = new([]);
        FamilyHoldAnnouncer announcer = new(inner);
        SteamClient client = new();

        announcer.SetRichPresence(null);
        announcer.SetCustomTitle("t");
        announcer.SetOnlineStatus(OnlineStatus.Away);
        announcer.Announce(client, client.GetHandler<SteamFriends>()!);
        announcer.ClearPresence(client, client.GetHandler<SteamFriends>()!);

        Assert.Equal(["rich", "title", "status", "announce", "clear"], inner.Calls);
    }

    private sealed class RecordingAnnouncer(IReadOnlyList<uint> apps) : IGamePresenceAnnouncer
    {
        public List<IReadOnlyList<uint>> Sets { get; } = [];

        public List<string> Calls { get; } = [];

        public IReadOnlyList<uint> AppIds => apps;

        public void SetApps(IReadOnlyList<uint> appIds) => Sets.Add(appIds);

        public void SetRichPresence(IReadOnlyDictionary<string, string>? richPresence) => Calls.Add("rich");

        public void SetCustomTitle(string? customTitle) => Calls.Add("title");

        public void SetOnlineStatus(OnlineStatus status) => Calls.Add("status");

        public void Announce(SteamClient client, SteamFriends friends) => Calls.Add("announce");

        public void ClearPresence(SteamClient client, SteamFriends friends) => Calls.Add("clear");
    }
}
