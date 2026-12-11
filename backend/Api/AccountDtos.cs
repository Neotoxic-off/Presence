using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

internal sealed record AccountDto(
    string Username,
    string? PersonaName,
    string? PersonaState,
    uint AppId,
    IReadOnlyList<uint> ExtraAppIds,
    string? GameName,
    bool HasPassword,
    bool AutoStart,
    double HumanizeHours,
    string Profile,
    IReadOnlyDictionary<string, string>? RichPresence,
    bool HasSharedSecret,
    bool HasDiscordWebhook,
    double GoalHours,
    IReadOnlyDictionary<uint, double> GoalHoursByApp,
    bool ManuallyPaused,
    string Status,
    string? LastError,
    long EmulatedMinutes,
    long? SteamPlaytimeMinutes,
    IReadOnlyList<GamePlaytime> EmulatedByGame,
    IReadOnlyList<DailyPlaytime> Daily,
    ConnectionCounters Counters,
    string? PinnedAchievement,
    AchievementProgress? Achievements,
    string TokenState,
    long? TokenExpiresAt,
    string? CustomGameTitle,
    AccountHealth? Health,
    bool FarmCards,
    IReadOnlyList<CardDropGame>? CardDrops)
{
    public static AccountDto From(AccountRecord account, AccountSnapshot snapshot) => new(
        account.Username,
        snapshot.PersonaName,
        snapshot.PersonaState,
        account.AppId,
        account.ExtraAppIds,
        account.GameName ?? snapshot.ResolvedGameName,
        !string.IsNullOrEmpty(account.Password),
        account.AutoStart,
        account.HumanizeHoursPerDay,
        account.Profile.ToString(),
        account.RichPresence,
        !string.IsNullOrEmpty(account.SharedSecret),
        !string.IsNullOrEmpty(account.DiscordWebhookUrl),
        account.GoalHours,
        account.GoalHoursByApp,
        snapshot.ManuallyPaused,
        snapshot.Status.ToString(),
        snapshot.LastError,
        snapshot.EmulatedMinutes,
        snapshot.SteamPlaytimeMinutes,
        snapshot.EmulatedByGame,
        snapshot.Daily,
        snapshot.Counters,
        account.PinnedAchievement,
        snapshot.Achievements,
        snapshot.Token.State,
        snapshot.Token.ExpiresAt,
        account.CustomGameTitle,
        snapshot.Health,
        account.FarmCards,
        snapshot.CardDrops);
}

/// <summary>Pins the achievement to chase, or clears it when the name is empty.</summary>
internal sealed record PinAchievementRequest(string? ApiName);

/// <summary>Apps whose free license should be claimed; empty = the announced games.</summary>
internal sealed record FreeLicenseRequest(uint[]? AppIds);

/// <summary>
/// Achievement list for one account. <paramref name="Ready"/> is false while
/// the worker is stopped or still fetching, which is a normal state rather
/// than an error.
/// </summary>
internal sealed record AchievementListResponse(
    bool Ready,
    bool Connected,
    string? PinnedAchievement,
    IReadOnlyList<AchievementInfo> Achievements);

internal sealed record CreateAccountRequest(
    string? Username,
    string? Password,
    string? GuardCode,
    uint? AppId,
    uint[]? ExtraAppIds,
    string? GameName,
    bool? AutoStart,
    double? HumanizeHours,
    string? Profile,
    Dictionary<string, string>? RichPresence,
    string? SharedSecret,
    double? GoalHours,
    // Per-app goals in hours (app id → hours); replaces the whole map when sent.
    Dictionary<uint, double>? GoalHoursByApp,
    // Per-account Discord webhook; empty string clears it back to the global one.
    string? DiscordWebhookUrl,
    // Shown on the profile as the game played; empty string turns it off.
    string? CustomGameTitle = null);

internal sealed record UpdateAccountRequest(
    string? Password,
    string? GuardCode,
    uint? AppId,
    uint[]? ExtraAppIds,
    string? GameName,
    bool? AutoStart,
    double? HumanizeHours,
    string? Profile,
    Dictionary<string, string>? RichPresence,
    string? SharedSecret,
    double? GoalHours,
    // Per-app goals in hours (app id → hours); replaces the whole map when sent.
    Dictionary<uint, double>? GoalHoursByApp,
    // Per-account Discord webhook; empty string clears it back to the global one.
    string? DiscordWebhookUrl,
    // Shown on the profile as the game played; empty string turns it off.
    string? CustomGameTitle = null,
    // Card-drop farming on/off; absent keeps the stored value.
    bool? FarmCards = null);
