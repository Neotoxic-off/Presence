using System.Text.Json;

namespace Presence.Authentication;

public static class SteamTokens
{
    /// <summary>
    /// Expiry of a Steam refresh token (a JWT), or null when it cannot be parsed.
    /// </summary>
    public static DateTimeOffset? GetExpiry(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        string[] parts = token.Split('.');

        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');

            using JsonDocument document = JsonDocument.Parse(Convert.FromBase64String(payload));

            return document.RootElement.TryGetProperty("exp", out JsonElement exp)
                ? DateTimeOffset.FromUnixTimeSeconds(exp.GetInt64())
                : null;
        }
        catch
        {
            return null;
        }
    }
}
