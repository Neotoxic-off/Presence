using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Presence.Notifications;

/// <summary>
/// Telegram bot API sendMessage: one HTML message per batch, at most 4096
/// characters, with the first game art as a large link preview.
/// </summary>
internal sealed partial class TelegramWebhook : IWebhookService
{
    public const string TokenError = "token must be a Telegram bot token from @BotFather (123456789:AA…)";
    public const string ChatError = "chatId must be a numeric chat id (e.g. -1001234567890) or a public @channel";

    private const int MaxLength = 4096;

    public string DisplayName => "Telegram";

    public string? Problem(WebhookSettings settings)
    {
        if (settings.Token is null || !BotToken().IsMatch(settings.Token))
        {
            return TokenError;
        }

        return settings.ChatId is not null && ChatId().IsMatch(settings.ChatId) ? null : ChatError;
    }

    /// <summary>The chat only: it is no credential without the bot token.</summary>
    public string Hint(WebhookSettings settings) => $"chat {settings.ChatId}";

    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now)
    {
        if (embeds.Count == 0)
        {
            return [];
        }

        string? image = embeds.Select(embed => embed.ImageUrl).FirstOrDefault(MessageText.IsWebUrl);
        JsonObject body = MessageText.Object(
            ("chat_id", settings.ChatId),
            ("text", MessageText.JoinHtmlWithin([.. embeds.Select(embed => MessageText.Section(embed, withTitle: true))], MaxLength)),
            ("parse_mode", "HTML"),
            ("link_preview_options", image is null
                ? MessageText.Object(("is_disabled", true))
                : MessageText.Object(("url", image), ("prefer_large_media", true), ("show_above_text", true))));

        // The token is part of the path: the HTTP client of the notifier logs no URL.
        return [new OutboundRequest(new Uri($"https://api.telegram.org/bot{settings.Token}/sendMessage"), MessageText.Serialize(body))];
    }

    /// <summary>The bot id, a colon, then the secret part.</summary>
    [GeneratedRegex("^[0-9]{1,20}:[A-Za-z0-9_-]{30,64}$")]
    private static partial Regex BotToken();

    [GeneratedRegex("^(-?[0-9]{1,20}|@[A-Za-z][A-Za-z0-9_]{3,31})$")]
    private static partial Regex ChatId();
}
