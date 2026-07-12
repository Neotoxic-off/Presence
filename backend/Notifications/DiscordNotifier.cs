using System.Net.Http.Json;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// Fire-and-forget Discord webhook notifications as embeds.
/// Disabled when no URL is set.
/// </summary>
public sealed class DiscordNotifier
{
    public const uint Red = 0xED4245;
    public const uint Orange = 0xE67E22;
    public const uint Green = 0x57F287;
    public const uint Pink = 0xEB459E;
    public const uint Gray = 0x95A5A6;

    private static readonly HttpClient Http = new();

    private readonly string? _webhookUrl;
    private readonly ILogger _logger;

    public DiscordNotifier(string? webhookUrl, ILogger logger)
    {
        _webhookUrl = webhookUrl;
        _logger = logger;
    }

    /// <summary>One embed of a webhook message.</summary>
    public sealed record Embed(
        string Title,
        string Description,
        uint Color,
        string? ImageUrl = null,
        string? ThumbnailUrl = null,
        IReadOnlyList<(string Name, string Value)>? Fields = null,
        string? AuthorName = null,
        string? AuthorAvatarUrl = null,
        string? AuthorUrl = null,
        string? Url = null);

    public void Notify(
        string title,
        string description,
        uint color,
        string? imageUrl = null,
        string? thumbnailUrl = null,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? authorName = null,
        string? authorAvatarUrl = null)
    {
        NotifyBatch([
            new Embed(title, description, color, imageUrl, thumbnailUrl, fields, authorName, authorAvatarUrl),
        ]);
    }

    /// <summary>
    /// Sends several embeds in one webhook message (chunked by Discord's limit
    /// of 10 embeds per message).
    /// </summary>
    public void NotifyBatch(IReadOnlyList<Embed> embeds)
    {
        if (string.IsNullOrWhiteSpace(_webhookUrl) || embeds.Count == 0)
        {
            return;
        }

        foreach (Embed[] chunk in embeds.Chunk(10))
        {
            Dictionary<string, object> payload = new()
            {
                ["embeds"] = chunk.Select(BuildEmbed).ToArray(),
            };

            _ = Task.Run(async () =>
            {
                try
                {
                    await Http.PostAsJsonAsync(_webhookUrl, payload);
                }
                catch (Exception exception)
                {
                    _logger.Debug(exception, "Discord webhook failed");
                }
            });
        }
    }

    private static Dictionary<string, object> BuildEmbed(Embed spec)
    {
        Dictionary<string, object> embed = new()
        {
            ["title"] = spec.Title,
            ["description"] = spec.Description,
            ["color"] = spec.Color,
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
            ["footer"] = new { text = "Presence · Steam" },
        };

        if (spec.Url is not null)
        {
            embed["url"] = spec.Url;
        }

        if (spec.ImageUrl is not null)
        {
            embed["image"] = new { url = spec.ImageUrl };
        }

        if (spec.ThumbnailUrl is not null)
        {
            embed["thumbnail"] = new { url = spec.ThumbnailUrl };
        }

        if (spec.Fields is { Count: > 0 })
        {
            embed["fields"] = spec.Fields
                .Select(field => new { name = field.Name, value = field.Value, inline = true })
                .ToArray();
        }

        // Player identity lives inside the embed (author line + avatar icon),
        // so the webhook keeps its own bot name/avatar as the message sender.
        if (!string.IsNullOrWhiteSpace(spec.AuthorName))
        {
            Dictionary<string, object> author = new() { ["name"] = spec.AuthorName };

            if (!string.IsNullOrWhiteSpace(spec.AuthorAvatarUrl))
            {
                author["icon_url"] = spec.AuthorAvatarUrl;
            }

            if (!string.IsNullOrWhiteSpace(spec.AuthorUrl))
            {
                author["url"] = spec.AuthorUrl;
            }

            embed["author"] = author;
        }

        return embed;
    }
}
