using System.Globalization;
using System.Text.Json;

namespace Presence.Authentication;

internal static class SteamTokens
{
    private static readonly long MinUnixSeconds = DateTimeOffset.MinValue.ToUnixTimeSeconds();
    private static readonly long MaxUnixSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    /// <summary>
    /// Expiry of a Steam refresh token (a JWT), or null when it cannot be parsed.
    /// </summary>
    public static DateTimeOffset? GetExpiry(string? token) =>
        ReadClaim(token, "exp") is { ValueKind: JsonValueKind.Number } exp
            && exp.TryGetInt64(out long seconds)
            && seconds >= MinUnixSeconds
            && seconds <= MaxUnixSeconds
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null;

    /// <summary>
    /// SteamID64 the token was issued to (its <c>sub</c> claim), or null when it
    /// cannot be parsed.
    /// </summary>
    public static ulong? GetSteamId(string? token) =>
        ReadClaim(token, "sub") is { ValueKind: JsonValueKind.String } sub
            && ulong.TryParse(sub.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong steamId)
                ? steamId
                : null;

    /// <summary>One claim of the JWT payload, cloned out of the parsed document; null when absent or unreadable.</summary>
    private static JsonElement? ReadClaim(string? token, string name)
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

        string payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        byte[] json = new byte[payload.Length];

        if (!Convert.TryFromBase64String(payload, json, out int length))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json.AsMemory(0, length));

            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out JsonElement claim)
                    ? claim.Clone()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
