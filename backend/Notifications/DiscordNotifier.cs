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
        if (string.IsNullOrWhiteSpace(_webhookUrl))
        {
            return;
        }

        Dictionary<string, object> embed = new()
        {
            ["title"] = title,
            ["description"] = description,
            ["color"] = color,
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
            ["footer"] = new { text = "Presence" },
        };

        if (imageUrl is not null)
        {
            embed["image"] = new { url = imageUrl };
        }

        if (thumbnailUrl is not null)
        {
            embed["thumbnail"] = new { url = thumbnailUrl };
        }

        if (fields is { Count: > 0 })
        {
            embed["fields"] = fields
                .Select(field => new { name = field.Name, value = field.Value, inline = true })
                .ToArray();
        }

        Dictionary<string, object> payload = new()
        {
            ["embeds"] = new[] { embed },
        };

        // Top-level username/avatar make the message appear to come from the
        // player, with their Steam avatar as the author picture.
        if (!string.IsNullOrWhiteSpace(authorName))
        {
            payload["username"] = authorName;
        }

        if (!string.IsNullOrWhiteSpace(authorAvatarUrl))
        {
            payload["avatar_url"] = authorAvatarUrl;
        }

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
