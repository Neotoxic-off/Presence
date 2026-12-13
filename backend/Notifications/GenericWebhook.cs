using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Presence.Notifications;

/// <summary>
/// Any HTTP endpoint: a JSON POST of the neutral notification model (see
/// README, "Generic webhook"), signed with HMAC-SHA256 of the body when the
/// integration has a signing secret.
/// </summary>
internal sealed class GenericWebhook : IWebhookService
{
    public const string UrlError = "url must be an http(s) URL without user info";
    public const string SignatureHeader = "X-Presence-Signature";

    public string DisplayName => "Webhook";

    /// <summary>A new random signing secret: 64 hex characters.</summary>
    public static string NewSigningSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>"sha256=" and the lowercase hex HMAC-SHA256 of the UTF-8 body.</summary>
    public static string Signature(string secret, string body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    public string? Problem(WebhookSettings settings) =>
        WebhookRules.WebUrl(settings.Url, allowHttp: true) is null ? UrlError : null;

    /// <summary>The host only: the path or query may hold a token.</summary>
    public string Hint(WebhookSettings settings)
    {
        string host = new Uri(settings.Url ?? string.Empty).Authority;
        return settings.SigningSecret is null ? host : $"{host} · signed";
    }

    public IReadOnlyList<OutboundRequest> Format(
        IReadOnlyList<DiscordNotifier.Embed> embeds, WebhookSettings settings, DateTimeOffset now)
    {
        if (embeds.Count == 0)
        {
            return [];
        }

        string at = now.ToString("O");
        string body = MessageText.Serialize(MessageText.Object(
            ("version", 1),
            ("source", "presence"),
            ("sentAt", at),
            ("notifications", new JsonArray([.. embeds.Select(embed => Notification(embed, at))]))));
        Dictionary<string, string>? headers = settings.SigningSecret is null
            ? null
            : new() { [SignatureHeader] = Signature(settings.SigningSecret, body) };

        return [new OutboundRequest(new Uri(settings.Url ?? string.Empty), body, headers)];
    }

    private static JsonObject Notification(DiscordNotifier.Embed embed, string at) => MessageText.Object(
        ("title", embed.Title),
        ("description", MessageText.WithoutEscapes(embed.Description)),
        ("level", MessageText.Level(embed.Color)),
        ("color", MessageText.Hex(embed.Color)),
        ("url", MessageText.UrlOrNull(embed.Url)),
        ("imageUrl", MessageText.UrlOrNull(embed.ImageUrl)),
        ("author", string.IsNullOrWhiteSpace(embed.AuthorName)
            ? null
            : MessageText.Object(
                ("name", embed.AuthorName),
                ("avatarUrl", MessageText.UrlOrNull(embed.AuthorAvatarUrl)),
                ("url", MessageText.UrlOrNull(embed.AuthorUrl)))),
        ("fields", new JsonArray([.. (embed.Fields ?? []).Select(field => MessageText.Object(
            ("name", field.Name),
            ("value", MessageText.WithoutEscapes(field.Value)),
            ("inline", embed.InlineFields)))])),
        ("footer", embed.FooterText ?? "Presence"),
        ("timestamp", at));
}
