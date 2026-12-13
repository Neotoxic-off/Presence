using System.Text.Json;
using System.Text.Json.Serialization;

namespace Presence.Notifications;

/// <summary>Discord: rich embeds, up to 10 per message.</summary>
internal sealed class DiscordWebhook : IWebhookService
{
    public const string UrlError = "url must be a Discord webhook URL (https://discord.com/api/webhooks/...)";

    /// <summary>The app icon beside every footer: chat services fetch it themselves, so it must be public.</summary>
    public const string IconUrl = "https://raw.githubusercontent.com/Neotoxic-off/Presence/master/docs/icon.png";

    private const int EmbedsPerMessage = 10;

    public string DisplayName => "Discord";

    /// <summary>
    /// True for a real Discord webhook URL only — the value is posted to blindly by
    /// the notifier, so anything else would turn the app into a request proxy.
    /// </summary>
    public static bool IsValid(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
        && parsed.Scheme == Uri.UriSchemeHttps
        && parsed.Host is "discord.com" or "discordapp.com" or "ptb.discord.com"
        && parsed.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal);

    public string? Problem(WebhookSettings settings) =>
        settings.Url is { Length: <= WebhookRules.MaxUrlLength } url && IsValid(url) ? null : UrlError;

    /// <summary>"discord.com/…/5678": the host and the end of the webhook id, never any of its token.</summary>
    public string Hint(WebhookSettings settings) => PathHint(new Uri(settings.Url ?? string.Empty));

    /// <summary>The host and the end of the third path segment: /api/webhooks/{id} or /services/T/{B}.</summary>
    public static string PathHint(Uri url)
    {
        string[] segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string id = segments.Length > 2 ? segments[2] : string.Empty;

        return $"{url.Host}/…/{id[Math.Max(0, id.Length - 4)..]}";
    }

    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now)
    {
        Uri url = new(settings.Url ?? string.Empty);

        return [.. embeds.Chunk(EmbedsPerMessage).Select(chunk => new OutboundRequest(
            url,
            JsonSerializer.Serialize(new WebhookMessage([.. chunk.Select(embed => BuildEmbed(embed, now))]), JsonSerializerOptions.Web)))];
    }

    private static EmbedPayload BuildEmbed(DiscordNotifier.Embed spec, DateTimeOffset now) => new(
        NullIfBlank(spec.Title),
        NullIfBlank(spec.Description),
        spec.Color,
        now.ToString("O"),
        new FooterPayload(spec.FooterText ?? "Presence", IconUrl),
        spec.Url,
        spec.ImageUrl is null ? null : new ImagePayload(spec.ImageUrl),
        spec.ThumbnailUrl is null ? null : new ImagePayload(spec.ThumbnailUrl),
        spec.Fields is { Count: > 0 }
            ? [.. spec.Fields.Select(field => new FieldPayload(field.Name, field.Value, spec.InlineFields))]
            : null,
        BuildAuthor(spec));

    // Player identity lives inside the embed (author line + avatar icon),
    // so the webhook keeps its own bot name/avatar as the message sender.
    private static AuthorPayload? BuildAuthor(DiscordNotifier.Embed spec) =>
        string.IsNullOrWhiteSpace(spec.AuthorName)
            ? null
            : new AuthorPayload(spec.AuthorName, NullIfBlank(spec.AuthorAvatarUrl), NullIfBlank(spec.AuthorUrl));

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // Discord's webhook body. Property order is the wire order; unset optional
    // members are left out rather than sent as null.
    private sealed record WebhookMessage(EmbedPayload[] Embeds);

    private sealed record EmbedPayload(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
        uint Color,
        string Timestamp,
        FooterPayload Footer,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImagePayload? Image,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImagePayload? Thumbnail,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldPayload[]? Fields,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AuthorPayload? Author);

    private sealed record FooterPayload(string Text, [property: JsonPropertyName("icon_url")] string IconUrl);

    private sealed record ImagePayload(string Url);

    private sealed record FieldPayload(string Name, string Value, bool Inline);

    private sealed record AuthorPayload(
        string Name,
        [property: JsonPropertyName("icon_url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconUrl,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url);
}
