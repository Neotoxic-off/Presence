using System.Net.Http.Json;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// Fire-and-forget Discord webhook notifications. Disabled when no URL is set.
/// </summary>
public sealed class DiscordNotifier
{
    private static readonly HttpClient Http = new();

    private readonly string? _webhookUrl;
    private readonly ILogger _logger;

    public DiscordNotifier(string? webhookUrl, ILogger logger)
    {
        _webhookUrl = webhookUrl;
        _logger = logger;
    }

    public void Notify(string message)
    {
        if (string.IsNullOrWhiteSpace(_webhookUrl))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Http.PostAsJsonAsync(_webhookUrl, new { content = message });
            }
            catch (Exception exception)
            {
                _logger.Debug(exception, "Discord webhook failed");
            }
        });
    }
}
