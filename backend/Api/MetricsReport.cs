using Presence.Notifications;
using Presence.Steam;
using Presence.Steam.Insights;

namespace Presence.Api;

/// <summary>
/// One account in the fleet: its state, lifetime counters, token expiry and
/// its last 7 days. Counts and timings only, never an error text or a secret.
/// </summary>
internal sealed record AccountMetrics(
    string Username,
    string Status,
    ConnectionState Connection,
    string TokenState,
    long? TokenExpiresAt,
    long Connects,
    long Disconnects,
    long SessionConflicts,
    int Reconnects,
    double? UptimePercent,
    IReadOnlyList<double?> DailyUptime,
    DateTimeOffset? LastClaimAt)
{
    public static AccountMetrics Of(
        string username,
        AccountSnapshot snapshot,
        bool running,
        IReadOnlyList<TimelineSegment> segments,
        DateTimeOffset? lastClaimAt,
        DateTimeOffset now) => new(
        username,
        snapshot.Status.ToString(),
        HealthTimeline.StateOf(snapshot.Status, running),
        snapshot.Token.State,
        snapshot.Token.ExpiresAt,
        snapshot.Counters.Connects,
        snapshot.Counters.Disconnects,
        snapshot.Counters.SessionConflicts,
        HealthTimeline.Reconnects(segments),
        HealthTimeline.UptimePercent(segments),
        HealthTimeline.DailyUptime(segments, now),
        lastClaimAt);
}

/// <summary>How an integration's last post went: never its URL, token or error text. The id links to its row in Settings.</summary>
internal sealed record WebhookMetrics(string Id, string Name, WebhookKind Kind, bool Enabled, bool? LastOk, DateTimeOffset? LastAt)
{
    public static WebhookMetrics Of(Webhook webhook) => new(
        webhook.Id, webhook.Name, webhook.Kind, webhook.Enabled, webhook.LastDelivery?.Ok, webhook.LastDelivery?.At);
}

/// <summary>The process itself: signed-in sessions, time since start and working set.</summary>
internal sealed record ProcessMetrics(int ActiveSessions, long UptimeSeconds, long MemoryBytes);

/// <summary>The Admin's fleet view, built only from data the backend already keeps.</summary>
internal sealed record MetricsReport(
    int Online,
    int Total,
    IReadOnlyList<AccountMetrics> Accounts,
    IReadOnlyList<WebhookMetrics> Webhooks,
    ProcessMetrics Process)
{
    public static MetricsReport Of(
        IReadOnlyList<AccountMetrics> accounts,
        IEnumerable<Webhook> webhooks,
        ProcessMetrics process) => new(
        accounts.Count(account => account.Connection == ConnectionState.Connected),
        accounts.Count,
        accounts,
        [.. webhooks.Select(WebhookMetrics.Of)],
        process);
}
