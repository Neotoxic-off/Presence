using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Presence.Steam.Insights;

[JsonConverter(typeof(JsonStringEnumConverter<ConnectionState>))]
internal enum ConnectionState
{
    Connected,
    BackingOff,
    Disconnected,
}

internal sealed record ConnectionChange(DateTimeOffset At, ConnectionState State);

internal sealed record TimelineSegment(ConnectionState State, DateTimeOffset From, DateTimeOffset To);

/// <summary>The state changes of one account and when it was last sampled.</summary>
internal sealed class AccountTimeline
{
    public List<ConnectionChange> Changes { get; init; } = [];

    public DateTimeOffset LastSeen { get; set; }
}

/// <summary>
/// Connected / backing off / disconnected over the last 7 days per account,
/// sampled every minute from the workers' status. Only changes are kept
/// (bounded), and the file is written on a change or every 10 minutes, so a
/// gap in the samples (the app was down) reads as disconnected.
/// </summary>
internal sealed class HealthTimeline
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);
    public static readonly TimeSpan SampleInterval = TimeSpan.FromMinutes(1);

    /// <summary>No sample for this long means the app was not running.</summary>
    public static readonly TimeSpan GapThreshold = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(10);

    public const int MaxChangesPerAccount = 2_000;

    private readonly JsonStateFile<Dictionary<string, AccountTimeline>> _file;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, AccountTimeline> _timelines;
    private DateTimeOffset _lastSave;

    public HealthTimeline(JsonStateFile<Dictionary<string, AccountTimeline>> file, TimeProvider clock)
    {
        _file = file;
        _clock = clock;
        _timelines = new(file.Load(), StringComparer.OrdinalIgnoreCase);
        _lastSave = clock.GetUtcNow();
    }

    /// <summary>Logged on, trying to (or waiting to retry), or not running at all.</summary>
    public static ConnectionState StateOf(WorkerStatus status, bool running) => status switch
    {
        WorkerStatus.InGame or WorkerStatus.Paused or WorkerStatus.PlayingElsewhere => ConnectionState.Connected,
        _ when !running => ConnectionState.Disconnected,
        WorkerStatus.Stopped => ConnectionState.Disconnected,
        _ => ConnectionState.BackingOff,
    };

    /// <summary>Records one sample of every account.</summary>
    public void Sample(IEnumerable<(string Username, ConnectionState State)> samples)
    {
        DateTimeOffset now = _clock.GetUtcNow();

        lock (_gate)
        {
            bool changed = false;
            HashSet<string> sampled = new(StringComparer.OrdinalIgnoreCase);

            foreach ((string username, ConnectionState state) in samples)
            {
                sampled.Add(username);
                changed |= Record(username, state, now);
            }

            // Every account is sampled, so one missing was deleted.
            foreach (string deleted in _timelines.Keys.Where(key => !sampled.Contains(key)).ToList())
            {
                changed |= _timelines.Remove(deleted);
            }

            if (changed || now - _lastSave >= SaveInterval)
            {
                _file.Save(_timelines);
                _lastSave = now;
            }
        }
    }

    /// <summary>The account's segments clipped to the last 7 days, oldest first; empty when never sampled.</summary>
    public IReadOnlyList<TimelineSegment> Segments(string username)
    {
        DateTimeOffset now = _clock.GetUtcNow();

        lock (_gate)
        {
            return _timelines.TryGetValue(username, out AccountTimeline? timeline)
                ? SegmentsOf(timeline.Changes, now - Window, now)
                : [];
        }
    }

    public static IReadOnlyList<TimelineSegment> SegmentsOf(
        IReadOnlyList<ConnectionChange> changes,
        DateTimeOffset windowStart,
        DateTimeOffset now)
    {
        List<TimelineSegment> segments = [];

        for (int index = 0; index < changes.Count; index++)
        {
            DateTimeOffset from = changes[index].At > windowStart ? changes[index].At : windowStart;
            DateTimeOffset to = index + 1 < changes.Count ? changes[index + 1].At : now;

            if (to > from)
            {
                segments.Add(new TimelineSegment(changes[index].State, from, to));
            }
        }

        return segments;
    }

    /// <summary>Share of the observed time spent connected, 0–100; null before any observed time.</summary>
    public static double? UptimePercent(IReadOnlyList<TimelineSegment> segments)
    {
        double observed = segments.Sum(segment => (segment.To - segment.From).TotalSeconds);
        double connected = segments
            .Where(segment => segment.State == ConnectionState.Connected)
            .Sum(segment => (segment.To - segment.From).TotalSeconds);

        return observed > 0 ? Math.Round(100 * connected / observed, 1) : null;
    }

    /// <summary>
    /// Uptime of each 24-hour slice of the window ending at <paramref name="now"/>, oldest first;
    /// null for a slice never observed. Slices, not calendar days: the server does not know the viewer's time zone.
    /// </summary>
    public static IReadOnlyList<double?> DailyUptime(IReadOnlyList<TimelineSegment> segments, DateTimeOffset now) =>
        [.. Enumerable.Range(0, Window.Days).Select(day =>
        {
            DateTimeOffset from = now - Window + TimeSpan.FromDays(day);
            DateTimeOffset to = from.AddDays(1);
            return UptimePercent([.. segments
                .Where(segment => segment.To > from && segment.From < to)
                .Select(segment => segment with
                {
                    From = segment.From > from ? segment.From : from,
                    To = segment.To < to ? segment.To : to,
                })]);
        })];

    /// <summary>Times the account came back online after being off or backing off.</summary>
    public static int Reconnects(IReadOnlyList<TimelineSegment> segments) =>
        segments.Skip(1).Zip(segments, (current, previous) => (current, previous))
            .Count(pair => pair.current.State == ConnectionState.Connected && pair.previous.State != ConnectionState.Connected);

    [ExcludeFromCodeCoverage(Justification = "Timer loop; every decision is in Sample, which is tested.")]
    public async Task RunAsync(
        Func<IEnumerable<(string Username, ConnectionState State)>> sample,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Sample(sample());
                await Task.Delay(SampleInterval, _clock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>True when the timeline gained a change.</summary>
    private bool Record(string username, ConnectionState state, DateTimeOffset now)
    {
        if (!_timelines.TryGetValue(username, out AccountTimeline? timeline))
        {
            timeline = new AccountTimeline();
            _timelines[username] = timeline;
        }

        int before = timeline.Changes.Count;

        if (before > 0
            && now - timeline.LastSeen > GapThreshold
            && timeline.Changes[^1].State != ConnectionState.Disconnected)
        {
            timeline.Changes.Add(new ConnectionChange(timeline.LastSeen, ConnectionState.Disconnected));
        }

        if (timeline.Changes.Count == 0 || timeline.Changes[^1].State != state)
        {
            timeline.Changes.Add(new ConnectionChange(now, state));
        }

        bool changed = timeline.Changes.Count != before;
        timeline.LastSeen = now;
        Prune(timeline.Changes, now - Window);
        return changed;
    }

    /// <summary>Keeps the change in force at the window start, and at most <see cref="MaxChangesPerAccount"/>.</summary>
    private static void Prune(List<ConnectionChange> changes, DateTimeOffset windowStart)
    {
        int expired = changes.FindIndex(change => change.At > windowStart) switch
        {
            -1 => changes.Count - 1,
            int firstInWindow => Math.Max(firstInWindow - 1, 0),
        };

        changes.RemoveRange(0, Math.Max(expired, changes.Count - MaxChangesPerAccount));
    }
}
