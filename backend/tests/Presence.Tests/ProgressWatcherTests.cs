using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Serilog.Core;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

public sealed class ProgressWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-progress-").FullName;
    private readonly InstantClock _clock = new();
    private readonly FakeProgressAccounts _accounts = new();
    private readonly FakeProgressAccount _alice = new();
    private readonly DiscoveryQueue _discovery;
    private readonly ProgressWatcher _watcher;

    public ProgressWatcherTests()
    {
        _accounts.Live["alice"] = _alice;
        _discovery = new DiscoveryQueue(Store("discovery.json"), _clock);
        _watcher = new ProgressWatcher(
            _accounts,
            new ProgressChecks(
                new FamilyHolds(_clock),
                new FamilyChangeLog(Store("changelog.json")),
                new LevelUps(Store("levels.json")),
                _discovery),
            _clock);
        _alice.FakeLive.IdledAppIds = [730];
        _alice.FakeLive.Membership = FamilySharingTests.Membership(group: null);
        _alice.FakeLive.Library = FamilySharingTests.Library((730, FamilySharingTests.Lender));
        _alice.ChangeLog = new CFamilyGroups_GetChangeLog_Response();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private AccountIdStore Store(string name) => new(Path.Combine(_directory, name), Logger.None);

    [Fact]
    public async Task TickAsync_RunsHoldsEachTick_SlowChecksOnlyWhenDue()
    {
        _alice.FamilyRunningApps = [new FamilyPlay(730, FamilySharingTests.Lender)];

        await _watcher.TickAsync(CancellationToken.None);
        _alice.PlayerLevel = 13;
        _clock.Now += ProgressWatcher.TickInterval;
        await _watcher.TickAsync(CancellationToken.None);

        Assert.Equal([730u], _alice.HeldFamilyApps);
        Assert.Equal([0u], _alice.BadgeLevelReads);
        Assert.Empty(_alice.FakeLive.Notifications);
    }

    [Fact]
    public async Task TickAsync_SixHoursLater_ChecksTheLevelAgain()
    {
        await _watcher.TickAsync(CancellationToken.None);
        _alice.PlayerLevel = 13;
        _clock.Now += ProgressWatcher.LevelInterval;

        await _watcher.TickAsync(CancellationToken.None);

        Assert.Equal("Level up", Assert.Single(_alice.FakeLive.Notifications).Title);
    }

    [Fact]
    public async Task TickAsync_OptedIn_ClearsTheDiscoveryQueueOncePerDay()
    {
        await _discovery.SetEnabledAsync("alice", enabled: true);
        _alice.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(1));

        await _watcher.TickAsync(CancellationToken.None);
        _alice.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(2));
        await _watcher.TickAsync(CancellationToken.None);

        Assert.Equal([1u], _alice.Skipped);
    }

    [Fact]
    public async Task TickAsync_StoppedAccount_IsSkipped()
    {
        ProgressWatcher watcher = new(new StoppedAccounts(), new ProgressChecks(
            new FamilyHolds(_clock), new FamilyChangeLog(Store("a.json")), new LevelUps(Store("b.json")), _discovery), _clock);

        await watcher.TickAsync(CancellationToken.None);

        Assert.Empty(_alice.BadgeLevelReads);
    }

    private sealed class StoppedAccounts : IProgressAccounts
    {
        public IReadOnlyList<string> RunningUsernames => ["alice"];

        public IProgressAccount? FindProgress(string username) => null;
    }
}
