using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

/// <summary>
/// An account as a visitor sees it. An allowlist, not a copy of
/// <see cref="AccountDto"/> with holes: a field added there later stays
/// hidden from visitors until it is added here on purpose. No token, wallet,
/// health, error text or settings.
/// </summary>
internal sealed record VisitorAccountDto(
    string Username,
    string? PersonaName,
    string? PersonaState,
    string Status,
    uint AppId,
    IReadOnlyList<uint> ExtraAppIds,
    string? GameName,
    long EmulatedMinutes,
    long? SteamPlaytimeMinutes,
    IReadOnlyList<GamePlaytime> EmulatedByGame,
    IReadOnlyList<DailyPlaytime> Daily,
    AchievementProgress? Achievements,
    IReadOnlyList<CardDropGame>? CardDrops)
{
    public static VisitorAccountDto From(AccountRecord account, AccountSnapshot snapshot) => new(
        account.Username,
        snapshot.PersonaName,
        snapshot.PersonaState,
        snapshot.Status.ToString(),
        account.AppId,
        account.ExtraAppIds,
        account.GameName ?? snapshot.ResolvedGameName,
        snapshot.EmulatedMinutes,
        snapshot.SteamPlaytimeMinutes,
        snapshot.EmulatedByGame,
        snapshot.Daily,
        snapshot.Achievements,
        snapshot.CardDrops);
}

/// <summary>Activity lines and notifications a visitor must not read, even about their own accounts.</summary>
internal static class VisitorRedaction
{
    // shortcut: a keyword match on the text; mark sensitive items at their source if the wording drifts.
    private static readonly string[] SensitiveWords =
        [
            "token", "sign-in", "signed in", "device", "QR", "wallet", "Steam Guard", "VAC", "limited", "Family View", "re-link",
            "password", "email", "phone", "privacy", "private", "New message", "redeem", "Keys activated",
            "License removed", "Licenses removed", "License not removed", "Logon failed",
        ];

    // A key redeemer result reads "Key XXXXX-…: outcome".
    public static bool IsSensitive(string text) =>
        text.StartsWith("Key ", StringComparison.Ordinal)
        || SensitiveWords.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
}
