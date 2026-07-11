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

    private static readonly HttpClient Http = new();

    private readonly string? _webhookUrl;
    private readonly ILogger _logger;

    public DiscordNotifier(string? webhookUrl, ILogger logger)
    {
        _webhookUrl = webhookUrl;
        _logger = logger;
    }

    public void Notify(string title, string description, uint color)
    {
        if (string.IsNullOrWhiteSpace(_webhookUrl))
        {
            return;
        }

        var payload = new
        {
            embeds = new[]
            {
                new
                {
                    title,
                    description,
                    color,
                    timestamp = DateTimeOffset.UtcNow.ToString("O"),
                    footer = new { text = "Presence" },
                },
            },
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
