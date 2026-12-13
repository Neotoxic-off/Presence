using System.Text.Json.Nodes;

namespace Presence.Notifications;

/// <summary>
/// Microsoft Teams through a Workflows "post to a channel when a webhook
/// request is received" flow: one Adaptive Card, a container per embed.
/// The card must stay under 28 KB, so texts are shortened and embeds grouped by 5.
/// </summary>
internal sealed class TeamsWebhook : IWebhookService
{
    public const string UrlError =
        "url must be a Teams Workflows webhook URL (https://….logic.azure.com/… or https://….api.powerplatform.com/…)";

    private const int EmbedsPerCard = 5;

    private static readonly string[] Hosts = [".logic.azure.com", ".api.powerplatform.com"];

    public string DisplayName => "Microsoft Teams";

    public string? Problem(WebhookSettings settings) =>
        WebhookRules.WebUrl(settings.Url, allowHttp: false) is { } url
        && Hosts.Any(host => url.Host.EndsWith(host, StringComparison.OrdinalIgnoreCase))
            ? null
            : UrlError;

    /// <summary>The host only: the signature is in the query string.</summary>
    public string Hint(WebhookSettings settings) => new Uri(settings.Url ?? string.Empty).Host;

    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now)
    {
        Uri url = new(settings.Url ?? string.Empty);

        return [.. embeds.Chunk(EmbedsPerCard).Select(chunk => new OutboundRequest(url, MessageText.Serialize(Message(chunk, now))))];
    }

    private static JsonObject Message(DiscordNotifier.Embed[] embeds, DateTimeOffset now) => MessageText.Object(
        ("type", "message"),
        ("attachments", new JsonArray(MessageText.Object(
            ("contentType", "application/vnd.microsoft.card.adaptive"),
            ("content", MessageText.Object(
                ("$schema", "http://adaptivecards.io/schemas/adaptive-card.json"),
                ("type", "AdaptiveCard"),
                ("version", "1.4"),
                ("msteams", MessageText.Object(("width", "Full"))),
                ("body", new JsonArray([.. embeds.Select(embed => Container(embed, now))]))))))));

    private static JsonObject Container(DiscordNotifier.Embed embed, DateTimeOffset now) => MessageText.Object(
        ("type", "Container"),
        ("style", StyleOf(embed.Color)),
        ("items", new JsonArray([.. Items(embed, now)])));

    private static string StyleOf(uint color) => MessageText.Level(color) switch
    {
        NotificationFeed.Error => "attention",
        NotificationFeed.Warning => "warning",
        NotificationFeed.Success => "good",
        _ => "accent",
    };

    private static IEnumerable<JsonNode> Items(DiscordNotifier.Embed embed, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(embed.AuthorName))
        {
            yield return Author(embed);
        }

        if (!string.IsNullOrWhiteSpace(embed.Title))
        {
            // Teams documents no markdown escape: a plain title loses its brackets instead.
            string title = MessageText.BracketFree(MessageText.Truncate(embed.Title.Trim(), 200));
            yield return Text(MessageText.IsWebUrl(embed.Url) ? $"[{title}]({embed.Url})" : title, ("size", "Medium"), ("weight", "Bolder"));
        }

        if (!string.IsNullOrWhiteSpace(embed.Description))
        {
            yield return Text(MessageText.WithoutEscapes(MessageText.Truncate(embed.Description.Trim(), 2000)));
        }

        if (embed.Fields is { Count: > 0 } fields)
        {
            yield return MessageText.Object(
                ("type", "FactSet"),
                ("facts", new JsonArray([.. fields.Take(25).Select(field => MessageText.Object(
                    ("title", MessageText.BracketFree(MessageText.Truncate(field.Name, 100))),
                    ("value", MessageText.WithoutEscapes(MessageText.Truncate(field.Value, 300)))))])));
        }

        if (MessageText.IsWebUrl(embed.ImageUrl))
        {
            yield return MessageText.Object(("type", "Image"), ("url", embed.ImageUrl), ("size", "Stretch"), ("altText", MessageText.Plain(embed.Title)));
        }

        yield return Text($"{embed.FooterText ?? "Presence"} · {MessageText.FormatDate(now)}", ("size", "Small"), ("isSubtle", true));
    }

    private static JsonObject Author(DiscordNotifier.Embed embed)
    {
        string author = MessageText.BracketFree(embed.AuthorName ?? string.Empty);
        string name = MessageText.IsWebUrl(embed.AuthorUrl) ? $"[{author}]({embed.AuthorUrl})" : author;
        JsonObject text = Text(name, ("weight", "Bolder"));

        if (!MessageText.IsWebUrl(embed.AuthorAvatarUrl))
        {
            return text;
        }

        return MessageText.Object(
            ("type", "ColumnSet"),
            ("columns", new JsonArray(
                MessageText.Object(
                    ("type", "Column"),
                    ("width", "auto"),
                    ("items", new JsonArray(MessageText.Object(
                        ("type", "Image"), ("url", embed.AuthorAvatarUrl), ("size", "Small"), ("style", "Person"), ("altText", embed.AuthorName))))),
                MessageText.Object(
                    ("type", "Column"),
                    ("width", "stretch"),
                    ("verticalContentAlignment", "Center"),
                    ("items", new JsonArray(text))))));
    }

    private static JsonObject Text(string text, params ReadOnlySpan<(string Name, JsonNode? Value)> style)
    {
        JsonObject block = MessageText.Object(("type", "TextBlock"), ("text", text), ("wrap", true));

        foreach ((string name, JsonNode? value) in style)
        {
            block[name] = value;
        }

        return block;
    }
}
