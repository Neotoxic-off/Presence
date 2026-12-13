using System.Globalization;
using Presence.Notifications;

namespace Presence.Steam.Insights;

/// <summary>
/// One account's health over the last 7 days, from data the backend already
/// keeps: the timeline, the worker's counters and last error, the token, the
/// activity log and the last insight reads.
/// </summary>
internal sealed record AccountHealthReport(
    string Status,
    double? UptimePercent,
    int Reconnects,
    long Disconnects,
    long SessionConflicts,
    string? LastError,
    string TokenState,
    long? TokenExpiresAt,
    DateTimeOffset? LastClaimAt,
    DateTimeOffset? LastInsightReadAt,
    DateTimeOffset WindowStart,
    IReadOnlyList<TimelineSegment> Segments)
{
    /// <summary>The activity-log messages a successful claim writes (worker licenses, Points Shop).</summary>
    private static readonly string[] ClaimMessagePrefixes = ["Free license added", "Free Points Shop items claimed"];

    public static AccountHealthReport Of(
        AccountSnapshot snapshot,
        IReadOnlyList<TimelineSegment> segments,
        DateTimeOffset? lastClaimAt,
        DateTimeOffset? lastInsightReadAt,
        DateTimeOffset windowStart) => new(
        snapshot.Status.ToString(),
        HealthTimeline.UptimePercent(segments),
        HealthTimeline.Reconnects(segments),
        snapshot.Counters.Disconnects,
        snapshot.Counters.SessionConflicts,
        snapshot.LastError,
        snapshot.Token.State,
        snapshot.Token.ExpiresAt,
        lastClaimAt,
        lastInsightReadAt,
        windowStart,
        segments);

    /// <summary>
    /// The newest successful claim of the account in the activity log.
    /// shortcut: the log keeps the last 200 events of all accounts, so an old claim falls out; persist it if that matters.
    /// </summary>
    public static DateTimeOffset? LastClaimOf(IEnumerable<ActivityEvent> events, string username) =>
        events
            .Where(entry => entry.Level == "success"
                && string.Equals(entry.Username, username, StringComparison.OrdinalIgnoreCase)
                && ClaimMessagePrefixes.Any(prefix => entry.Message.StartsWith(prefix, StringComparison.Ordinal)))
            .Select(entry => DateTimeOffset.TryParse(entry.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at) ? at : (DateTimeOffset?)null)
            .Max();

    /// <summary>The newest of the insight reads, null when none happened this run.</summary>
    public static DateTimeOffset? Latest(params DateTimeOffset?[] reads) => reads.Max();
}
