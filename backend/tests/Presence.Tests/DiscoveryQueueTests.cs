using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class DiscoveryQueueTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-discovery-").FullName;
    private readonly InstantClock _clock = new();
    private readonly FakeProgressAccount _account = new();
    private readonly DiscoveryQueue _queue;

    public DiscoveryQueueTests() =>
        _queue = new DiscoveryQueue(new AccountIdStore(Path.Combine(_directory, "optin.json"), Logger.None), _clock);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task ClearAsync_StopsAfterThreeQueues_WithADelayAfterEachSkip()
    {
        for (int index = 0; index < 4; index++)
        {
            _account.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(1, 2));
        }

        (ClearOutcome outcome, DiscoveryRun? run) = await _queue.ClearAsync(_account, CancellationToken.None);

        Assert.Equal(ClearOutcome.Cleared, outcome);
        Assert.Equal((3, 6), (run?.Queues, run?.Skipped));
        Assert.Equal("Discovery queue: 3 queue(s) cleared, 6 game(s) seen", run?.Message);
        Assert.Single(_account.DiscoveryQueues);
        Assert.Equal(Enumerable.Repeat(DiscoveryQueue.ItemDelay, 6), _clock.Waits);
        Assert.Equal(("info", run?.Message), Assert.Single(_account.FakeLive.Events));
    }

    [Fact]
    public async Task ClearAsync_LongQueue_SkipsAtMostFifteen()
    {
        _account.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue([.. Enumerable.Range(1, 40).Select(id => (uint)id)]));

        (_, DiscoveryRun? run) = await _queue.ClearAsync(_account, CancellationToken.None);

        Assert.Equal(DiscoveryQueue.MaxItemsPerQueue, _account.Skipped.Count);
        Assert.Equal("Discovery queue: 1 queue(s) cleared, 15 game(s) seen — Steam stopped answering", run?.Message);
    }

    [Fact]
    public async Task ClearAsync_ExhaustedQueue_Stops()
    {
        _account.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(1));
        _account.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue());

        (_, DiscoveryRun? run) = await _queue.ClearAsync(_account, CancellationToken.None);

        Assert.Equal("Discovery queue: 1 queue(s) cleared, 1 game(s) seen — Steam has no more queue today", run?.Message);
    }

    [Fact]
    public async Task ClearAsync_RefusedSkip_StopsWithoutCountingTheQueue()
    {
        _account.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(1, 2, 3));
        _account.RefusedSkips.Add(2);

        (_, DiscoveryRun? run) = await _queue.ClearAsync(_account, CancellationToken.None);

        Assert.Equal([1u, 2u], _account.Skipped);
        Assert.Equal((0, 1), (run?.Queues, run?.Skipped));
    }

    [Fact]
    public async Task ClearAsync_SteamSilent_SaysSoAndWaitsADayBeforeTheAutoRun()
    {
        await _queue.SetEnabledAsync("alice", enabled: true);

        (ClearOutcome outcome, DiscoveryRun? run) = await _queue.ClearAsync(_account, CancellationToken.None);

        Assert.Equal((ClearOutcome.SteamDidNotAnswer, null), (outcome, run));
        Assert.False(_queue.IsDue("alice"));
        Assert.Equal("Discovery queue: Steam did not answer", _queue.StateOf("alice").LastRun?.Message);
    }

    [Fact]
    public async Task ClearAsync_WhileAlreadyClearing_Refuses()
    {
        ClearOutcome? second = null;
        // The first run's pause after its skip is where a second request lands.
        _clock.OnWait = _ => second ??= _queue.ClearAsync(_account, CancellationToken.None).Result.Outcome;
        _account.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(1));

        (ClearOutcome first, _) = await _queue.ClearAsync(_account, CancellationToken.None);

        Assert.Equal(ClearOutcome.AlreadyClearing, second);
        Assert.Equal(ClearOutcome.Cleared, first);
    }

    [Fact]
    public async Task IsDue_OnlyWhenOptedInAndADayAfterTheLastRun()
    {
        _account.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(1));
        bool offByDefault = _queue.IsDue("alice");

        await _queue.SetEnabledAsync("alice", enabled: true);
        bool dueOnceEnabled = _queue.IsDue("alice");
        await _queue.ClearAsync(_account, CancellationToken.None);
        bool dueRightAfter = _queue.IsDue("alice");
        _clock.Now += DiscoveryQueue.AutoInterval;
        bool dueADayLater = _queue.IsDue("alice");
        await _queue.SetEnabledAsync("alice", enabled: false);

        Assert.Equal((false, true, false, true), (offByDefault, dueOnceEnabled, dueRightAfter, dueADayLater));
        Assert.False(_queue.StateOf("alice").Enabled);
    }
}
