using Presence.Notifications;
using Presence.Steam;
using Presence.Steam.Insights;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The 7-day connection timeline: state mapping, changes only, gaps, window clipping, uptime and reconnects.</summary>
public sealed class HealthTimelineTests : IDisposable
{
    private static readonly DateTimeOffset Start = ManualClock.Start;

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-health-").FullName;
    private readonly ManualClock _clock = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(nameof(WorkerStatus.InGame), true, nameof(ConnectionState.Connected))]
    [InlineData(nameof(WorkerStatus.Paused), true, nameof(ConnectionState.Connected))]
    [InlineData(nameof(WorkerStatus.PlayingElsewhere), true, nameof(ConnectionState.Connected))]
    [InlineData(nameof(WorkerStatus.Connecting), true, nameof(ConnectionState.BackingOff))]
    [InlineData(nameof(WorkerStatus.Authenticating), true, nameof(ConnectionState.BackingOff))]
    [InlineData(nameof(WorkerStatus.InUseElsewhere), true, nameof(ConnectionState.BackingOff))]
    [InlineData(nameof(WorkerStatus.Error), true, nameof(ConnectionState.BackingOff))]
    [InlineData(nameof(WorkerStatus.Error), false, nameof(ConnectionState.Disconnected))]
    [InlineData(nameof(WorkerStatus.Stopped), false, nameof(ConnectionState.Disconnected))]
    [InlineData(nameof(WorkerStatus.Stopped), true, nameof(ConnectionState.Disconnected))]
    public void StateOf_MapsTheWorkerStatus(string status, bool running, string expected) =>
        Assert.Equal(Enum.Parse<ConnectionState>(expected), HealthTimeline.StateOf(Enum.Parse<WorkerStatus>(status), running));

    [Fact]
    public void Sample_KeepsOnlyChanges()
    {
        HealthTimeline timeline = NewTimeline();

        Sample(timeline, ConnectionState.BackingOff);
        Sample(timeline, ConnectionState.Connected);
        Sample(timeline, ConnectionState.Connected);
        Sample(timeline, ConnectionState.Connected);

        Assert.Equal(
            [
                new TimelineSegment(ConnectionState.BackingOff, Start, Start.AddMinutes(1)),
                new TimelineSegment(ConnectionState.Connected, Start.AddMinutes(1), Start.AddMinutes(4)),
            ],
            timeline.Segments("alice"));
    }

    [Fact]
    public void Sample_AfterAGap_ShowsTheAppWasDown()
    {
        HealthTimeline timeline = NewTimeline();
        Sample(timeline, ConnectionState.Connected);
        Sample(timeline, ConnectionState.Connected);
        _clock.Advance(TimeSpan.FromHours(1));

        Sample(timeline, ConnectionState.Connected);

        Assert.Equal(
            [ConnectionState.Connected, ConnectionState.Disconnected, ConnectionState.Connected],
            timeline.Segments("alice").Select(segment => segment.State));
        Assert.Equal(Start.AddMinutes(1), timeline.Segments("alice")[1].From);
    }

    [Fact]
    public void Sample_DeletedAccount_IsDroppedAndNotSaved()
    {
        HealthTimeline timeline = NewTimeline();
        timeline.Sample([("alice", ConnectionState.Connected), ("bob", ConnectionState.Connected)]);
        _clock.Advance(HealthTimeline.SampleInterval);

        timeline.Sample([("alice", ConnectionState.Connected)]);

        Assert.Empty(timeline.Segments("bob"));
        Assert.NotEmpty(timeline.Segments("alice"));
        Assert.Empty(NewTimeline().Segments("bob"));
    }

    [Fact]
    public void Sample_IsRememberedAcrossARestart()
    {
        Sample(NewTimeline(), ConnectionState.Connected);

        Assert.Equal(ConnectionState.Connected, Assert.Single(NewTimeline().Segments("alice")).State);
    }

    [Fact]
    public void Segments_UnknownAccount_IsEmpty() => Assert.Empty(NewTimeline().Segments("nobody"));

    [Fact]
    public void SegmentsOf_ClipsTheChangeInForceAtTheWindowStart() =>
        Assert.Equal(
            [
                new TimelineSegment(ConnectionState.Connected, Start.AddDays(1), Start.AddDays(2)),
                new TimelineSegment(ConnectionState.Disconnected, Start.AddDays(2), Start.AddDays(3)),
            ],
            HealthTimeline.SegmentsOf(
                [new(Start, ConnectionState.Connected), new(Start.AddDays(2), ConnectionState.Disconnected)],
                Start.AddDays(1),
                Start.AddDays(3)));

    [Fact]
    public void Sample_AfterMoreThanTheWindow_KeepsOnlyTheStateInForce()
    {
        HealthTimeline timeline = NewTimeline();
        Sample(timeline, ConnectionState.Connected);
        Sample(timeline, ConnectionState.BackingOff);
        _clock.Advance(HealthTimeline.Window + TimeSpan.FromDays(1));

        Sample(timeline, ConnectionState.Disconnected);

        TimelineSegment segment = Assert.Single(timeline.Segments("alice"));
        Assert.Equal(ConnectionState.Disconnected, segment.State);
        Assert.Equal(_clock.Now - HealthTimeline.Window, segment.From);
    }

    [Fact]
    public void UptimePercent_IsTheConnectedShareOfTheObservedTime()
    {
        IReadOnlyList<TimelineSegment> segments =
        [
            new(ConnectionState.Connected, Start, Start.AddHours(3)),
            new(ConnectionState.BackingOff, Start.AddHours(3), Start.AddHours(4)),
        ];

        Assert.Equal(75, HealthTimeline.UptimePercent(segments));
    }

    [Fact]
    public void UptimePercent_NothingObserved_IsNull() => Assert.Null(HealthTimeline.UptimePercent([]));

    [Fact]
    public void DailyUptime_SplitsTheWindowIntoSevenSlicesOldestFirst()
    {
        DateTimeOffset now = Start.AddDays(7);
        IReadOnlyList<TimelineSegment> segments =
        [
            // Slice 1 only half observed, all connected; slice 0 never observed.
            new(ConnectionState.Connected, Start.AddDays(1).AddHours(12), Start.AddDays(2)),
            // Straddles slices 2 and 3: the last 6 h of slice 2 and the first 6 h of slice 3.
            new(ConnectionState.Disconnected, Start.AddDays(3).AddHours(-6), Start.AddDays(3).AddHours(6)),
            new(ConnectionState.Connected, Start.AddDays(3).AddHours(6), now),
        ];

        Assert.Equal([null, 100, 0, 75, 100, 100, 100], HealthTimeline.DailyUptime(segments, now));
    }

    [Fact]
    public void Reconnects_CountsReturnsToConnected()
    {
        IReadOnlyList<TimelineSegment> segments = HealthTimeline.SegmentsOf(
            [
                new(Start, ConnectionState.Connected),
                new(Start.AddHours(1), ConnectionState.BackingOff),
                new(Start.AddHours(2), ConnectionState.Connected),
                new(Start.AddHours(3), ConnectionState.Disconnected),
                new(Start.AddHours(4), ConnectionState.Connected),
            ],
            Start,
            Start.AddHours(5));

        Assert.Equal(2, HealthTimeline.Reconnects(segments));
    }

    [Fact]
    public void LastClaimOf_IsTheNewestClaimOfThatAccount()
    {
        ActivityEvent[] events =
        [
            new("2026-12-03T10:00:00.0000000+00:00", "alice", "success", "Free license added — Game"),
            new("2026-12-04T10:00:00.0000000+00:00", "bob", "success", "Free license added — Game"),
            new("2026-12-05T10:00:00.0000000+00:00", "alice", "success", "Connected and shown in-game"),
            new("2026-12-02T10:00:00.0000000+00:00", "ALICE", "success", "Free Points Shop items claimed — Sticker"),
            new("2026-12-06T10:00:00.0000000+00:00", "alice", "warning", "Free license added — never"),
        ];

        Assert.Equal(
            new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero),
            AccountHealthReport.LastClaimOf(events, "alice"));
        Assert.Null(AccountHealthReport.LastClaimOf(events, "carol"));
    }

    [Fact]
    public void Latest_IsTheNewestRead() =>
        Assert.Equal(Start.AddHours(1), AccountHealthReport.Latest(Start, null, Start.AddHours(1)));

    private void Sample(HealthTimeline timeline, ConnectionState state)
    {
        timeline.Sample([("alice", state)]);
        _clock.Advance(HealthTimeline.SampleInterval);
    }

    private HealthTimeline NewTimeline() => new(
        new JsonStateFile<Dictionary<string, AccountTimeline>>(Path.Combine(_directory, "health-timeline.json"), Logger.None),
        _clock);
}
