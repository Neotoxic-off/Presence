using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// The one way out for every notification: each one is kept in the in-app
/// feed and posted, as embeds, to every configured Discord webhook.
/// </summary>
internal sealed partial class DiscordNotifier(
    WebhookStore webhooks,
    NotificationFeed feed,
    HttpClient http,
    TimeProvider clock,
    ILogger logger)
{
    public const uint Red = 0xED4245;
    public const uint Orange = 0xE67E22;
    public const uint Green = 0x57F287;
    public const uint Pink = 0xEB459E;
    public const uint Gray = 0x95A5A6;

    /// <summary>The HTTP client of the webhook posts, registered without request logging.</summary>
    public const string HttpClientName = "discord";

    /// <summary>Longest in-app detail line; the full text stays on Discord.</summary>
    public const int MaxDetailLength = 200;

    /// <summary>
    /// One embed of a webhook message. <paramref name="Username"/> is the account
    /// it is about: never sent to Discord, it links the in-app notification.
    /// A blank title or description is left out. <paramref name="InlineFields"/>
    /// off gives each field its own row, for values longer than a number.
    /// </summary>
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
        string? FooterText = null,
        string? Username = null,
        bool InlineFields = true);

    /// <summary>
    /// Records <paramref name="embeds"/> in the in-app feed now, then posts them
    /// in the background (chunked by Discord's limit of 10 embeds per message).
    /// With <paramref name="feedSummary"/>, the feed keeps only that embed: a
    /// roster or recap of every account would flood it.
    /// </summary>
    public void NotifyBatch(IReadOnlyList<Embed> embeds, Embed? feedSummary = null)
    {
        Record(feedSummary is null ? embeds : [feedSummary]);
        Task.Run(() => PostToAllAsync(embeds)).LogFailure(logger, "Discord notification failed");
    }

    /// <summary>
    /// Records <paramref name="embeds"/>, then posts them to every webhook at
    /// once, one message per chunk of 10. A failed post is logged, never thrown,
    /// and does not hold back the other webhooks: a notification must not break its caller.
    /// </summary>
    public async Task SendAsync(IReadOnlyList<Embed> embeds)
    {
        Record(embeds);
        await PostToAllAsync(embeds).ConfigureAwait(false);
    }

    /// <summary>Posts a short test message to <paramref name="target"/> only; true when Discord accepted it.</summary>
    public Task<bool> SendTestAsync(WebhookTarget target) =>
        PostAsync(target, new WebhookMessage([
            BuildEmbed(new Embed("Test notification", $"Presence notifications reach **{target.Name}**.", Green)),
        ]));

    private void Record(IReadOnlyList<Embed> embeds) => feed.Add([.. embeds.Select(ToDraft)]);

    private async Task PostToAllAsync(IReadOnlyList<Embed> embeds)
    {
        if (embeds.Count == 0)
        {
            return;
        }

        WebhookMessage[] messages = [.. embeds.Chunk(10).Select(chunk => new WebhookMessage([.. chunk.Select(BuildEmbed)]))];

        await Task.WhenAll(webhooks.Targets().Select(target => PostEachAsync(target, messages))).ConfigureAwait(false);
    }

    private async Task PostEachAsync(WebhookTarget target, WebhookMessage[] messages)
    {
        foreach (WebhookMessage message in messages)
        {
            await PostAsync(target, message).ConfigureAwait(false);
        }
    }

    /// <summary>Never logs the URL: it is a bearer credential.</summary>
    private async Task<bool> PostAsync(WebhookTarget target, WebhookMessage message)
    {
        try
        {
            using HttpResponseMessage response = await http.PostAsJsonAsync(target.Url, message).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                logger.Debug("Discord webhook {Name} answered {Status}", target.Name, (int)response.StatusCode);
            }

            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.Debug(exception, "Discord webhook {Name} failed", target.Name);
            return false;
        }
    }

    private static NotificationDraft ToDraft(Embed embed) =>
        new(embed.Username, embed.Title, DetailOf(embed), LevelOf(embed.Color));

    private static string LevelOf(uint color) => color switch
    {
        Red => NotificationFeed.Error,
        Orange => NotificationFeed.Warning,
        Green => NotificationFeed.Success,
        _ => NotificationFeed.Info,
    };

    /// <summary>The description, else the fields, as one short plain-text line.</summary>
    private static string DetailOf(Embed embed)
    {
        string text = embed.Description.Length > 0
            ? embed.Description
            : string.Join(" · ", (embed.Fields ?? []).Select(field => $"{field.Name}: {field.Value}"));
        string plain = MarkdownEscape().Replace(
            MarkdownLink().Replace(text, "$1").Replace("**", string.Empty, StringComparison.Ordinal), "$1");

        return plain.Length <= MaxDetailLength ? plain : plain[..(MaxDetailLength - 1)] + "…";
    }

    /// <summary>Discord's [text](url).</summary>
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    /// <summary>A markdown character escaped for Discord, as in "my\_acct".</summary>
    [GeneratedRegex(@"\\([\\*_~`|>\[\]()#-])")]
    private static partial Regex MarkdownEscape();

    private EmbedPayload BuildEmbed(Embed spec) => new(
        NullIfBlank(spec.Title),
        NullIfBlank(spec.Description),
        spec.Color,
        clock.GetUtcNow().ToString("O"),
        new FooterPayload(spec.FooterText ?? "Presence"),
        spec.Url,
        spec.ImageUrl is null ? null : new ImagePayload(spec.ImageUrl),
        spec.ThumbnailUrl is null ? null : new ImagePayload(spec.ThumbnailUrl),
        spec.Fields is { Count: > 0 }
            ? [.. spec.Fields.Select(field => new FieldPayload(field.Name, field.Value, spec.InlineFields))]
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

    private sealed record FooterPayload(string Text);

    private sealed record ImagePayload(string Url);

    private sealed record FieldPayload(string Name, string Value, bool Inline);

    private sealed record AuthorPayload(
        string Name,
        [property: JsonPropertyName("icon_url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconUrl,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url);
}
