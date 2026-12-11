using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// Fire-and-forget Discord webhook notifications as embeds.
/// Disabled when no URL is set.
/// </summary>
internal sealed class DiscordNotifier
{
    public const uint Red = 0xED4245;
    public const uint Orange = 0xE67E22;
    public const uint Green = 0x57F287;
    public const uint Pink = 0xEB459E;
    public const uint Gray = 0x95A5A6;

    private static readonly HttpClient Http = new();

    private readonly Uri? _webhook;
    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    public DiscordNotifier(string? webhookUrl, ILogger logger)
        : this(webhookUrl, Http, TimeProvider.System, logger)
    {
    }

    public DiscordNotifier(string? webhookUrl, HttpClient http, TimeProvider clock, ILogger logger)
    {
        _http = http;
        _clock = clock;
        _logger = logger;
        _webhook = ParseWebhook(webhookUrl);
    }

    /// <summary>One embed of a webhook message.</summary>
    internal sealed record Embed(
        string Title,
        string Description,
        uint Color,
        string? ImageUrl = null,
        string? ThumbnailUrl = null,
        IReadOnlyList<(string Name, string Value)>? Fields = null,
        string? AuthorName = null,
        string? AuthorAvatarUrl = null,
        string? AuthorUrl = null,
        string? Url = null,
        string? FooterText = null);

    /// <summary>
    /// Sends several embeds in one webhook message (chunked by Discord's limit
    /// of 10 embeds per message).
    /// </summary>
    public void NotifyBatch(IReadOnlyList<Embed> embeds) =>
        Task.Run(() => SendAsync(embeds)).LogFailure(_logger, "Discord notification failed");

    /// <summary>
    /// Posts <paramref name="embeds"/>, one message per chunk of 10. A failed
    /// post is logged, never thrown: a notification must not break its caller.
    /// </summary>
    public async Task SendAsync(IReadOnlyList<Embed> embeds)
    {
        if (_webhook is null || embeds.Count == 0)
        {
            return;
        }

        foreach (Embed[] chunk in embeds.Chunk(10))
        {
            WebhookMessage message = new([.. chunk.Select(BuildEmbed)]);

            try
            {
                using HttpResponseMessage response = await _http.PostAsJsonAsync(_webhook, message).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.Debug("Discord webhook answered {Status}", (int)response.StatusCode);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                _logger.Debug(exception, "Discord webhook failed");
            }
        }
    }

    /// <summary>Null when notifications are off: no URL, or one that is not an absolute http(s) URL.</summary>
    private Uri? ParseWebhook(string? webhookUrl)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            return null;
        }

        if (Uri.TryCreate(webhookUrl.Trim(), UriKind.Absolute, out Uri? webhook)
            && (webhook.Scheme == Uri.UriSchemeHttps || webhook.Scheme == Uri.UriSchemeHttp))
        {
            return webhook;
        }

        _logger.Warning("Discord webhook URL is not an absolute http(s) URL; notifications are off");
        return null;
    }

    private EmbedPayload BuildEmbed(Embed spec) => new(
        spec.Title,
        spec.Description,
        spec.Color,
        _clock.GetUtcNow().ToString("O"),
        new FooterPayload(spec.FooterText ?? "Presence · Steam"),
        spec.Url,
        spec.ImageUrl is null ? null : new ImagePayload(spec.ImageUrl),
        spec.ThumbnailUrl is null ? null : new ImagePayload(spec.ThumbnailUrl),
        spec.Fields is { Count: > 0 }
            ? [.. spec.Fields.Select(field => new FieldPayload(field.Name, field.Value, Inline: true))]
            : null,
        BuildAuthor(spec));

    // Player identity lives inside the embed (author line + avatar icon),
    // so the webhook keeps its own bot name/avatar as the message sender.
    private static AuthorPayload? BuildAuthor(Embed spec) =>
        string.IsNullOrWhiteSpace(spec.AuthorName)
            ? null
            : new AuthorPayload(spec.AuthorName, NullIfBlank(spec.AuthorAvatarUrl), NullIfBlank(spec.AuthorUrl));

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // Discord's webhook body. Property order is the wire order; unset optional
    // members are left out rather than sent as null.
    private sealed record WebhookMessage(EmbedPayload[] Embeds);

    private sealed record EmbedPayload(
        string Title,
        string Description,
        uint Color,
        string Timestamp,
        FooterPayload Footer,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImagePayload? Image,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImagePayload? Thumbnail,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldPayload[]? Fields,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AuthorPayload? Author);

    private sealed record FooterPayload(string Text);

    private sealed record ImagePayload(string Url);

    private sealed record FieldPayload(string Name, string Value, bool Inline);

    private sealed record AuthorPayload(
        string Name,
        [property: JsonPropertyName("icon_url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconUrl,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url);
}
