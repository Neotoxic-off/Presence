using Presence.Api;
using Presence.Notifications;
using Presence.Steam;
using Presence.Steam.Insights;
using Xunit;

namespace Presence.Tests;

public sealed class MetricsReportTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static AccountSnapshot Snapshot(WorkerStatus status) => new(
        status,
        LastError: "kept out of the metrics",
        PersonaName: null,
        PersonaState: null,
        ResolvedGameName: null,
        ManuallyPaused: false,
        EmulatedMinutes: 0,
        SteamPlaytimeMinutes: null,
        EmulatedByGame: [],
        Daily: [],
        Counters: new ConnectionCounters(Connects: 5, Auths: 4, Disconnects: 3, SessionConflicts: 2),
        Achievements: null,
        Token: new TokenHealth(TokenHealth.Expiring, 1_800_000_000),
        Health: null);

    private static AccountMetrics Account(WorkerStatus status, bool running) =>
        AccountMetrics.Of("alice", Snapshot(status), running, [], lastClaimAt: null, Start);

    private static Webhook Hook(DeliveryStatus? lastDelivery) =>
        new("id", WebhookKind.Discord, "Main", "hint", "encrypted", Start, Enabled: true, lastDelivery);

    [Fact]
    public void AccountOf_CarriesTheCountersTokenAndLastSevenDays()
    {
        TimelineSegment[] segments =
        [
            new(ConnectionState.Connected, Start, Start.AddHours(3)),
            new(ConnectionState.BackingOff, Start.AddHours(3), Start.AddHours(4)),
            new(ConnectionState.Connected, Start.AddHours(4), Start.AddHours(8)),
        ];

        var metrics = AccountMetrics.Of("alice", Snapshot(WorkerStatus.InGame), running: true, segments, Start.AddHours(5), Start.AddHours(8));

        // The list has no value equality: compared on its own.
        Assert.Equal(
            new AccountMetrics("alice", "InGame", ConnectionState.Connected, TokenHealth.Expiring, 1_800_000_000, 5, 3, 2, 1, 87.5, metrics.DailyUptime, Start.AddHours(5)),
            metrics);
        Assert.Equal([null, null, null, null, null, null, 87.5], metrics.DailyUptime);
    }

    [Fact]
    public void Of_CountsTheConnectedAccountsAsOnline()
    {
        AccountMetrics[] accounts =
        [
            Account(WorkerStatus.InGame, running: true),
            Account(WorkerStatus.Paused, running: true),
            Account(WorkerStatus.Connecting, running: true),
            Account(WorkerStatus.Stopped, running: false),
        ];

        var report = MetricsReport.Of(accounts, [], new ProcessMetrics(1, 60, 1024));

        Assert.Equal((2, 4), (report.Online, report.Total));
    }

    [Fact]
    public void Of_WithoutAccounts_IsZeroOfZero()
    {
        var report = MetricsReport.Of([], [], new ProcessMetrics(0, 0, 0));

        Assert.Equal((0, 0), (report.Online, report.Total));
    }

    [Fact]
    public void Of_KeepsOnlyTheDeliveryStatusOfEachWebhook()
    {
        DeliveryStatus failed = new(Ok: false, Start, Error: "https://discord.com/api/webhooks/1/SECRET answered 404");

        var report = MetricsReport.Of([], [Hook(failed), Hook(lastDelivery: null)], new ProcessMetrics(0, 0, 0));

        Assert.Equal(
            [new WebhookMetrics("id", "Main", WebhookKind.Discord, true, false, Start), new WebhookMetrics("id", "Main", WebhookKind.Discord, true, null, null)],
            report.Webhooks);
    }
}
