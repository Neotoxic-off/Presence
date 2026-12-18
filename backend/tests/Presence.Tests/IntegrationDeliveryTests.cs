using System.Net;
using Presence.Notifications;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Every notification reaches every enabled integration, whatever the others
/// do; each keeps the outcome of its last delivery, and no secret ever
/// reaches a log line or a status.
/// </summary>
public sealed class IntegrationDeliveryTests : IDisposable
{
    private const string DiscordUrl = "https://discord.com/api/webhooks/1/discord-secret";
    private const string SlackUrl = "https://hooks.slack.com/services/T/B/slack-secret";
    private const string BotToken = "123456789:AAH-telegram-secret-token-abcdefgh";
    private const string NtfyToken = "tk_ntfy-secret";
    private const string PushoverToken = "azGDORePK8gMaC0QOYAMyEEuzJnyUi";
    private const string UserKey = "uQiRzpo4DXghDmr9QzzfQu27cmVRsG";
    private const string HeartbeatUrl = "https://hc-ping.com/heartbeat-secret";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-integrations-").FullName;
    private readonly StubHttp _http = new(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
    private readonly LogCapture _log = new();
    private readonly WebhookStore _store;
    private readonly DiscordNotifier _notifier;

    public IntegrationDeliveryTests()
    {
        ManualClock clock = new();
        _store = new WebhookStore(Path.Combine(_directory, "webhooks.json"), new SecretCipher("test-key", Logger.None), clock, Logger.None);
        _notifier = new DiscordNotifier(
            _store,
            new NotificationFeed(Path.Combine(_directory, "notifications.json"), clock, Logger.None),
            _http.CreateClient(string.Empty),
            clock,
            _log.Logger);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task SendAsync_PostsOnceToEachEnabledIntegrationOnly()
    {
        _ = Add(WebhookKind.Discord, new(Url: DiscordUrl));
        _ = Add(WebhookKind.Telegram, new(Token: BotToken, ChatId: "1"));
        Webhook off = Add(WebhookKind.Slack, new(Url: SlackUrl));
        _ = _store.Update(off.Id, off.Name, enabled: false);

        await _notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal(
            [$"https://api.telegram.org/bot{BotToken}/sendMessage", DiscordUrl],
            _http.Requests.Select(request => request.Uri?.ToString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SendAsync_WhenServicesFail_StillDeliversToTheOthersAndKeepsEachStatus()
    {
        Webhook discord = Add(WebhookKind.Discord, new(Url: DiscordUrl));
        Webhook slack = Add(WebhookKind.Slack, new(Url: SlackUrl));
        Webhook telegram = Add(WebhookKind.Telegram, new(Token: BotToken, ChatId: "1"));
        Webhook ntfy = Add(WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "t"));
        _http.Respond = request => request.RequestUri?.Host switch
        {
            "hooks.slack.com" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            "api.telegram.org" => throw new HttpRequestException("connection refused"),
            "ntfy.sh" => throw new TaskCanceledException("timeout"),
            _ => new HttpResponseMessage(HttpStatusCode.NoContent),
        };

        await _notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal(
            [(true, null), (false, "HTTP 500"), (false, "network error"), (false, "timed out")],
            new[] { discord, slack, telegram, ntfy }.Select(webhook => (_store.LastDelivery(webhook.Id)?.Ok, _store.LastDelivery(webhook.Id)?.Error)));
    }

    [Fact]
    public async Task SendAsync_SendsTheCredentialHeaderOfTheService()
    {
        _ = Add(WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "t", Token: NtfyToken));

        await _notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal($"Bearer {NtfyToken}", Assert.Single(_http.Requests).Headers["Authorization"]);
    }

    [Fact]
    public async Task SendTestAsync_RecordsItsOutcomeAsTheStatus()
    {
        Webhook telegram = Add(WebhookKind.Telegram, new(Token: BotToken, ChatId: "1"));
        _http.Respond = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);

        DeliveryStatus status = await _notifier.SendTestAsync(_store.Decrypt(telegram) ?? throw new InvalidOperationException("not decrypted"));

        Assert.Equal(new DeliveryStatus(false, ManualClock.Start, "HTTP 401"), status);
        Assert.Equal(status, _store.LastDelivery(telegram.Id));
    }

    [Fact]
    public async Task FailedDeliveries_LogNoSecretAndKeepNoneInTheStatus()
    {
        string[] secrets = ["discord-secret", "slack-secret", "telegram-secret", "ntfy-secret", PushoverToken, UserKey];
        _ = Add(WebhookKind.Discord, new(Url: DiscordUrl));
        _ = Add(WebhookKind.Slack, new(Url: SlackUrl));
        _ = Add(WebhookKind.Telegram, new(Token: BotToken, ChatId: "1"));
        _ = Add(WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "t", Token: NtfyToken));
        _ = Add(WebhookKind.Pushover, new(Token: PushoverToken, UserKey: UserKey));
        _http.Respond = request => request.RequestUri?.Host is "discord.com" or "api.pushover.net"
            ? throw new HttpRequestException($"No such host is known. ({request.RequestUri.Host}:443)")
            : new HttpResponseMessage(HttpStatusCode.BadRequest);

        await _notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        string logged = _log.AllText();
        string statuses = string.Join('\n', _store.GetAll().Select(webhook => _store.LastDelivery(webhook.Id)));
        Assert.Equal(5, _store.GetAll().Count(webhook => _store.LastDelivery(webhook.Id)?.Ok == false));
        Assert.All(secrets, secret =>
        {
            Assert.DoesNotContain(secret, logged, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, statuses, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task SendAsync_SkipsHeartbeats()
    {
        _ = Add(WebhookKind.Discord, new(Url: DiscordUrl));
        _ = Add(WebhookKind.Heartbeat, new(Url: HeartbeatUrl));

        await _notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal([DiscordUrl], _http.Requests.Select(request => request.Uri?.ToString()));
    }

    [Fact]
    public async Task PingHeartbeatsAsync_PingsEachEnabledHeartbeatOnlyAndKeepsItsStatus()
    {
        _ = Add(WebhookKind.Discord, new(Url: DiscordUrl));
        Webhook heartbeat = Add(WebhookKind.Heartbeat, new(Url: HeartbeatUrl));
        Webhook off = Add(WebhookKind.Heartbeat, new(Url: "https://hc-ping.com/off"));
        _ = _store.Update(off.Id, off.Name, enabled: false);
        _http.Respond = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        await _notifier.PingHeartbeatsAsync();

        Assert.Equal([HeartbeatUrl], _http.Requests.Select(request => request.Uri?.ToString()));
        Assert.Equal((false, "HTTP 503"), (_store.LastDelivery(heartbeat.Id)?.Ok, _store.LastDelivery(heartbeat.Id)?.Error));
    }

    [Fact]
    public async Task SendAsync_WhenRateLimited_PostsAgainAfterTheWaitAndSucceeds()
    {
        Webhook discord = Add(WebhookKind.Discord, new(Url: DiscordUrl));
        int calls = 0;
        _http.Respond = _ => Interlocked.Increment(ref calls) == 1 ? RateLimited("0") : new HttpResponseMessage(HttpStatusCode.NoContent);

        await _notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal((2, true), (_http.Requests.Count, _store.LastDelivery(discord.Id)?.Ok));
    }

    [Fact]
    public async Task SendAsync_WhenStillRateLimited_GivesUpAfterTheRetries()
    {
        Webhook discord = Add(WebhookKind.Discord, new(Url: DiscordUrl));
        _http.Respond = _ => RateLimited("0");

        await _notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal((1 + DiscordNotifier.MaxRateLimitRetries, "HTTP 429"), (_http.Requests.Count, _store.LastDelivery(discord.Id)?.Error));
    }

    [Theory]
    [InlineData(429, "30", 30.0)]
    [InlineData(429, "Tue, 01 Dec 2026 12:00:10 GMT", 10.0)]
    [InlineData(429, "Tue, 01 Dec 2026 11:59:00 GMT", 0.0)]
    [InlineData(429, "61", null)]
    [InlineData(429, null, null)]
    [InlineData(503, "5", null)]
    public void RetryAfterOf_WaitsWhatA429AsksWithinAMinute(int status, string? header, double? expectedSeconds)
    {
        using HttpResponseMessage response = new((HttpStatusCode)status);
        response.Headers.TryAddWithoutValidation("Retry-After", header);

        Assert.Equal(expectedSeconds, DiscordNotifier.RetryAfterOf(response, ManualClock.Start)?.TotalSeconds);
    }

    private static HttpResponseMessage RateLimited(string retryAfter)
    {
        HttpResponseMessage response = new(HttpStatusCode.TooManyRequests);
        response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }

    private Webhook Add(WebhookKind kind, WebhookSettings settings) =>
        _store.Add(kind, kind.ToString(), settings).Webhook ?? throw new InvalidOperationException("not added");
}
