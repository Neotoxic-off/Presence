namespace Presence.Notifications;

/// <summary>
/// An uptime monitor's ping URL (Healthchecks.io, Uptime Kuma push, Better
/// Stack…): no notification goes there, only a bare POST every
/// <see cref="DiscordNotifier.HeartbeatInterval"/>, so the monitor alerts when
/// Presence stops answering.
/// </summary>
internal sealed class HeartbeatWebhook : IWebhookService
{
    public const string UrlError = "url must be an http(s) URL without user info";

    public string DisplayName => "Heartbeat";

    public string? Problem(WebhookSettings settings) =>
        WebhookRules.WebUrl(settings.Url, allowHttp: true) is null ? UrlError : null;

    /// <summary>The host only: the path of a ping URL is its secret.</summary>
    public string Hint(WebhookSettings settings) => new Uri(settings.Url ?? string.Empty).Authority;

    /// <summary>One empty ping whatever <paramref name="embeds"/> holds: the monitor reads only that it came.</summary>
    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now) =>
        [new OutboundRequest(new Uri(settings.Url ?? string.Empty), string.Empty)];
}
