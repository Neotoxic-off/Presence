using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Presence.Notifications;

/// <summary>
/// ntfy (ntfy.sh or self-hosted): a JSON publish to the server root with a
/// markdown message, a priority from the level, the link as click action and
/// the game art as attachment. Messages over 4096 bytes would become a file.
/// </summary>
internal sealed partial class NtfyWebhook : IWebhookService
{
    public const string UrlError = "url must be the ntfy server (https://ntfy.sh, or http(s)://your-server)";
    public const string TopicError = "topic must be 1-64 letters, digits, - or _";
    public const string TokenError = "token must be an ntfy access token (tk_…) of at most 128 characters, without spaces";

    private const int MaxMessageLength = 3500;

    /// <summary>A topic this short would be easy to guess from its last characters.</summary>
    private const int MaxHiddenTopicLength = 8;

    public string DisplayName => "ntfy";

    public string? Problem(WebhookSettings settings)
    {
        if (WebhookRules.ServerUrl(settings.Url) is null)
        {
            return UrlError;
        }

        if (settings.Topic is null || !Topic().IsMatch(settings.Topic))
        {
            return TopicError;
        }

        return settings.Token is null || HeaderToken().IsMatch(settings.Token) ? null : TokenError;
    }

    /// <summary>
    /// The host and the end of the topic: on a public server the topic is the
    /// password, so a short one shows nothing of it.
    /// </summary>
    public string Hint(WebhookSettings settings)
    {
        string topic = settings.Topic ?? string.Empty;
        string tail = topic.Length > MaxHiddenTopicLength ? WebhookRules.Tail(topic, 3) : "…";

        return $"{new Uri(settings.Url ?? string.Empty).Host}/{tail}";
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
            ("topic", settings.Topic),
            ("title", MessageText.TextOrNull(MessageText.Truncate(MessageText.Plain(first.Title), 250))),
            ("message", MessageText.Truncate(MessageText.Markdown(message.Length > 0 ? message : first.Title), MaxMessageLength)),
            ("markdown", true),
            ("priority", MessageText.Level(first.Color) == NotificationFeed.Error ? 4 : 3),
            ("click", MessageText.UrlOrNull(first.Url)),
            ("icon", MessageText.UrlOrNull(first.AuthorAvatarUrl)),
            ("attach", MessageText.UrlOrNull(embeds.Select(embed => embed.ImageUrl).FirstOrDefault(MessageText.IsWebUrl))));
        Dictionary<string, string>? headers = settings.Token is null ? null : new() { ["Authorization"] = $"Bearer {settings.Token}" };

        return [new OutboundRequest(WebhookRules.Under(new Uri(settings.Url ?? string.Empty), string.Empty), MessageText.Serialize(body), headers)];
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex Topic();

    /// <summary>Visible ASCII only: nothing that could break out of the header.</summary>
    [GeneratedRegex("^[!-~]{1,128}$")]
    private static partial Regex HeaderToken();
}
