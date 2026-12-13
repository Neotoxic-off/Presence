using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Steam.Insights;
using Xunit;

namespace Presence.Tests;

/// <summary>GET /api/admin/metrics on a real host: the fleet's counts and timings, never a secret.</summary>
public sealed class MetricsEndpointsTests : IAsyncLifetime
{
    private const string WebhookUrl = "https://discord.com/api/webhooks/123456789/SECRET-TOKEN";

    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync();
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 730 });
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    [Fact]
    public async Task Metrics_ReportsEveryAccountAndTheProcess()
    {
        Host.Services.GetRequiredService<HealthTimeline>().Sample([("alice", ConnectionState.Disconnected)]);

        JsonElement report = await GetJsonAsync();

        Assert.Equal((0, 2), (report.GetProperty("online").GetInt32(), report.GetProperty("total").GetInt32()));
        JsonElement alice = report.GetProperty("accounts").EnumerateArray().Single(account => account.GetProperty("username").GetString() == "alice");
        Assert.Equal(("Stopped", "Disconnected", "missing"), (
            alice.GetProperty("status").GetString(),
            alice.GetProperty("connection").GetString(),
            alice.GetProperty("tokenState").GetString()));
        Assert.Equal(7, alice.GetProperty("dailyUptime").GetArrayLength());
        JsonElement process = report.GetProperty("process");
        Assert.True(process.GetProperty("activeSessions").GetInt32() >= 1);
        Assert.True(process.GetProperty("memoryBytes").GetInt64() > 0);
    }

    [Fact]
    public async Task Metrics_ShowsAWebhookDeliveryButNeverItsUrlOrError()
    {
        WebhookStore webhooks = Host.Services.GetRequiredService<WebhookStore>();
        Webhook added = webhooks.Add(WebhookKind.Discord, "Main", new WebhookSettings(Url: WebhookUrl)).Webhook
            ?? throw new InvalidOperationException("not added");
        webhooks.RecordDelivery(added.Id, new DeliveryStatus(Ok: false, DateTimeOffset.UtcNow, Error: $"{WebhookUrl} answered 404"));

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/admin/metrics", UriKind.Relative));
        string body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("SECRET-TOKEN", body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        JsonElement webhook = document.RootElement.GetProperty("webhooks").EnumerateArray().Single();
        Assert.Equal((added.Id, "Main", false), (
            webhook.GetProperty("id").GetString(),
            webhook.GetProperty("name").GetString(),
            webhook.GetProperty("lastOk").GetBoolean()));
    }

    private async Task<JsonElement> GetJsonAsync()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/admin/metrics", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
