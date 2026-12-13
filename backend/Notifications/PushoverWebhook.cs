using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Presence.Notifications;

/// <summary>
/// Pushover: one HTML message per batch. Limits: title 250, message 1024,
/// URL 512 and URL title 100 characters.
/// </summary>
internal sealed partial class PushoverWebhook : IWebhookService
{
    public const string TokenError = "token must be the 30-character API token of your Pushover application";
    public const string UserKeyError = "userKey must be your 30-character Pushover user or group key";

    private static readonly Uri Endpoint = new("https://api.pushover.net/1/messages.json");

    public string DisplayName => "Pushover";

    public string? Problem(WebhookSettings settings)
    {
        if (settings.Token is null || !Key().IsMatch(settings.Token))
        {
            return TokenError;
        }

        return settings.UserKey is not null && Key().IsMatch(settings.UserKey) ? null : UserKeyError;
    }

    public string Hint(WebhookSettings settings) => $"user {WebhookRules.Tail(settings.UserKey ?? string.Empty, 4)}";

    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now)
    {
        if (embeds.Count == 0)
        {
            return [];
        }

        DiscordNotifier.Embed first = embeds[0];
        string title = MessageText.Truncate(MessageText.Plain(first.Title.Length > 0 ? first.Title : "Presence"), 250);
        string message = MessageText.JoinHtmlWithin([.. embeds.Select((embed, index) => MessageText.Section(embed, withTitle: index > 0))], 1024);
        JsonObject body = MessageText.Object(
            ("token", settings.Token),
            ("user", settings.UserKey),
            ("title", title),
            // Pushover refuses an empty message.
            ("message", message.Length > 0 ? message : MessageText.EscapeHtml(title)),
            ("html", 1),
            ("priority", MessageText.Level(first.Color) == NotificationFeed.Error ? 1 : 0),
            ("timestamp", now.ToUnixTimeSeconds()),
            ("url", first.Url is { Length: <= 512 } && MessageText.IsWebUrl(first.Url) ? first.Url : null),
            ("url_title", first.Url is { Length: <= 512 } && MessageText.IsWebUrl(first.Url) ? "Open" : null));

        return [new OutboundRequest(Endpoint, MessageText.Serialize(body))];
    }

    [GeneratedRegex("^[A-Za-z0-9]{30}$")]
    private static partial Regex Key();
}
