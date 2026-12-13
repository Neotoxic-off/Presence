using Process = System.Diagnostics.Process;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
using Presence.Steam.Insights;
using Presence.Users;

namespace Presence.Api;

/// <summary>The Admin's fleet metrics, read on demand: no stream, no loop, no storage of its own.</summary>
internal static class MetricsEndpoints
{
    /// <summary>The activity log's whole capacity: the last claim may be anywhere in it.</summary>
    private const int EventsScanned = 200;

    public static void MapMetricsEndpoints(this WebApplication app) =>
        // Role: Admin — the whole fleet, the sessions and the process, which operators and visitors must not see.
        app.MapGet("/api/admin/metrics", (
            IAccountRepository repository,
            PresenceManager manager,
            HealthTimeline timeline,
            WebhookStore webhooks,
            SessionStore sessions,
            TimeProvider clock) =>
        {
            IReadOnlyList<ActivityEvent> events = manager.GetRecentEvents(EventsScanned);
            DateTimeOffset now = clock.GetUtcNow();
            List<AccountMetrics> accounts = [.. repository.GetAll().Select(record => AccountMetrics.Of(
                record.Username,
                manager.GetSnapshot(record),
                manager.IsRunning(record.Username),
                timeline.Segments(record.Username),
                AccountHealthReport.LastClaimOf(events, record.Username),
                now))];
            using var process = Process.GetCurrentProcess();
            ProcessMetrics processMetrics = new(
                sessions.ActiveCount(),
                (long)(now - process.StartTime.ToUniversalTime()).TotalSeconds,
                process.WorkingSet64);
            return Results.Ok(MetricsReport.Of(accounts, webhooks.GetAll(), processMetrics));
        })
        .RequireRole(Role.Admin);
}
