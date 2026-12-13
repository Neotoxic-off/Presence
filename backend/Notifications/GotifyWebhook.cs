using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Presence.Notifications;

/// <summary>
/// Gotify (self-hosted): POST /message with the app token in a header, a
/// markdown message, and the link and game art in the client extras.
/// </summary>
internal sealed partial class GotifyWebhook : IWebhookService
{
    public const string UrlError = "url must be the Gotify server (http(s)://your-server)";
    public const string TokenError = "token must be a Gotify app token (letters, digits, . _ -, at most 128)";

    private const int MaxMessageLength = 4000;

    public string DisplayName => "Gotify";

    public string? Problem(WebhookSettings settings)
    {
        if (WebhookRules.ServerUrl(settings.Url) is null)
        {
            return UrlError;
        }

        return settings.Token is not null && AppToken().IsMatch(settings.Token) ? null : TokenError;
    }

    /// <summary>The server: the token never shows.</summary>
    public string Hint(WebhookSettings settings)
    {
        Uri server = new(settings.Url ?? string.Empty);
        return $"{server.Authority}{server.AbsolutePath.TrimEnd('/')}";
    }

    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now)
    {
        if (embeds.Count == 0)
        {
            return [];
        }

        DiscordNotifier.Embed first = embeds[0];
        string message = string.Join("\n\n", embeds.Select((embed, index) => MessageText.Section(embed, withTitle: index > 0)).Where(section => section.Length > 0));
        JsonObject body = MessageText.Object(
            ("title", MessageText.Truncate(MessageText.Plain(first.Title.Length > 0 ? first.Title : "Presence"), 250)),
            ("message", MessageText.Truncate(MessageText.Markdown(message.Length > 0 ? message : first.Title), MaxMessageLength)),
            ("priority", MessageText.Level(first.Color) == NotificationFeed.Error ? 8 : 5),
            ("extras", MessageText.Object(
                ("client::display", MessageText.Object(("contentType", "text/markdown"))),
                ("client::notification", Notification(first, embeds)))));
        Dictionary<string, string> headers = new() { ["X-Gotify-Key"] = settings.Token ?? string.Empty };

        return [new OutboundRequest(WebhookRules.Under(new Uri(settings.Url ?? string.Empty), "message"), MessageText.Serialize(body), headers)];
    }

    private static JsonObject? Notification(DiscordNotifier.Embed first, IReadOnlyList<DiscordNotifier.Embed> embeds)
    {
        JsonObject notification = MessageText.Object(
            ("click", MessageText.IsWebUrl(first.Url) ? MessageText.Object(("url", first.Url)) : null),
            ("bigImageUrl", MessageText.UrlOrNull(embeds.Select(embed => embed.ImageUrl).FirstOrDefault(MessageText.IsWebUrl))));

        return notification.Count > 0 ? notification : null;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,128}$")]
    private static partial Regex AppToken();
}
