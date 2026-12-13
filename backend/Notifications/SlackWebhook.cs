using System.Text.Json.Nodes;
using Presence.Steam.Activity;

namespace Presence.Notifications;

/// <summary>
/// Slack incoming webhook: one coloured attachment of Block Kit blocks per
/// embed. Limits: 50 blocks a message, 3000 characters a section, 10 fields
/// a section, 2000 characters a field.
/// </summary>
internal sealed class SlackWebhook : IWebhookService
{
    public const string UrlError = "url must be a Slack incoming webhook URL (https://hooks.slack.com/services/...)";

    /// <summary>At most 7 blocks an embed, so 35 a message.</summary>
    private const int EmbedsPerMessage = 5;

    private const int FieldsPerSection = 10;

    public string DisplayName => "Slack";

    public string? Problem(WebhookSettings settings) =>
        WebhookRules.WebUrl(settings.Url, allowHttp: false) is { Host: "hooks.slack.com" } url
        && url.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal)
            ? null
            : UrlError;

    /// <summary>"hooks.slack.com/…/B0C1": the end of the webhook id, never its secret.</summary>
    public string Hint(WebhookSettings settings) => DiscordWebhook.PathHint(new Uri(settings.Url ?? string.Empty));

    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now)
    {
        Uri url = new(settings.Url ?? string.Empty);

        return [.. embeds.Chunk(EmbedsPerMessage).Select(chunk => new OutboundRequest(url, MessageText.Serialize(Message(chunk, now))))];
    }

    private static JsonObject Message(DiscordNotifier.Embed[] embeds, DateTimeOffset now) => MessageText.Object(
        // The notification text of phones and screen readers.
        ("text", MessageText.Truncate(MessageText.Plain(embeds[0].Title.Length > 0 ? embeds[0].Title : embeds[0].Description), 150)),
        ("attachments", new JsonArray([.. embeds.Select(embed => Attachment(embed, now))])));

    private static JsonObject Attachment(DiscordNotifier.Embed embed, DateTimeOffset now) => MessageText.Object(
        ("color", MessageText.Hex(embed.Color)),
        ("blocks", new JsonArray([.. Blocks(embed, now)])));

    private static IEnumerable<JsonNode> Blocks(DiscordNotifier.Embed embed, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(embed.AuthorName))
        {
            yield return Context(
                MessageText.IsWebUrl(embed.AuthorAvatarUrl)
                    ? MessageText.Object(("type", "image"), ("image_url", embed.AuthorAvatarUrl), ("alt_text", embed.AuthorName))
                    : null,
                Mrkdwn(MessageText.Slack(MessageText.IsWebUrl(embed.AuthorUrl)
                    ? $"[{DiscordText.Escape(embed.AuthorName)}]({embed.AuthorUrl})"
                    : DiscordText.Escape(embed.AuthorName))));
        }

        string text = MessageText.Slack(MessageText.Section(embed with { Fields = null }, withTitle: true));

        if (text.Length > 0)
        {
            yield return MessageText.Object(("type", "section"), ("text", Mrkdwn(MessageText.Truncate(text, 3000))));
        }

        foreach (IEnumerable<(string Name, string Value)> fields in (embed.Fields ?? []).Chunk(FieldsPerSection).Take(2))
        {
            yield return MessageText.Object(
                ("type", "section"),
                ("fields", new JsonArray([.. fields.Select(field => Mrkdwn(MessageText.Truncate(MessageText.Slack($"**{DiscordText.Escape(field.Name)}**\n{field.Value}"), 2000)))])));
        }

        if (MessageText.IsWebUrl(embed.ImageUrl))
        {
            yield return MessageText.Object(("type", "image"), ("image_url", embed.ImageUrl), ("alt_text", MessageText.Plain(embed.Title)));
        }

        yield return Context(
            MessageText.Object(("type", "image"), ("image_url", DiscordWebhook.IconUrl), ("alt_text", "Presence")),
            Mrkdwn($"{embed.FooterText ?? "Presence"} · <!date^{now.ToUnixTimeSeconds()}^{{date_short_pretty}} {{time}}|{MessageText.FormatDate(now)}>"));
    }

    private static JsonObject Context(JsonNode? image, JsonNode text) => MessageText.Object(
        ("type", "context"),
        ("elements", new JsonArray([.. new[] { image, text }.OfType<JsonNode>()])));

    private static JsonObject Mrkdwn(string text) => MessageText.Object(("type", "mrkdwn"), ("text", text));
}
