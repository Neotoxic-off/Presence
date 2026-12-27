using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>A logon Steam refuses or ignores without hanging up is given up after a minute.</summary>
public sealed class LogonWatchdogTests
{
    private readonly TimerClock _clock = new();
    private readonly LogonWatchdog _watchdog;
    private int _overdue;

    public LogonWatchdogTests() => _watchdog = new LogonWatchdog(_clock, () => _overdue++);

    [Fact]
    public void Start_LogonNeverSucceeds_ReportsItOnceAfterAMinute()
    {
        _watchdog.Start();

        PendingTimer timer = Assert.Single(_clock.Timers);
        timer.Fire();

        Assert.Equal(TimeSpan.FromSeconds(60), timer.DueTime);
        Assert.Equal(Timeout.InfiniteTimeSpan, timer.Period);
        Assert.Equal(1, _overdue);
    }

    [Fact]
    public void Stop_BeforeTheTimeout_ReportsNothing()
    {
        _watchdog.Start();
        _watchdog.Stop();

        Assert.Single(_clock.Timers).Fire();

        Assert.Equal(0, _overdue);
    }

    [Fact]
    public void Stop_NeverStarted_DoesNothing()
    {
        _watchdog.Stop();

        Assert.Empty(_clock.Timers);
    }

    [Fact]
    public void Start_Again_DropsTheEarlierTimer()
    {
        _watchdog.Start();
        _watchdog.Start();

        _clock.Timers[0].Fire();
        Assert.Equal(0, _overdue);

        _clock.Timers[1].Fire();
        Assert.Equal(1, _overdue);
    }

    private sealed class TimerClock : TimeProvider
    {
        public List<PendingTimer> Timers { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            PendingTimer timer = new(() => callback(state), dueTime, period);
            Timers.Add(timer);
            return timer;
        }
    }

    private sealed class PendingTimer(Action callback, TimeSpan dueTime, TimeSpan period) : ITimer
    {
        private Action? _callback = callback;

        public TimeSpan DueTime => dueTime;

        public TimeSpan Period => period;

        public void Fire() => _callback?.Invoke();

        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose() => _callback = null;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
