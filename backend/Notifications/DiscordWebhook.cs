namespace Presence.Notifications;

internal static class DiscordWebhook
{
    /// <summary>
    /// True for a real Discord webhook URL only — the value is posted to blindly by
    /// the notifier, so anything else would turn the app into a request proxy.
    /// </summary>
    public static bool IsValid(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
        && parsed.Scheme == Uri.UriSchemeHttps
        && parsed.Host is "discord.com" or "discordapp.com" or "ptb.discord.com"
        && parsed.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal);
}
