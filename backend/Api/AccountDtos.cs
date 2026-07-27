using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

public sealed record AccountDto(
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
    double GoalHours,
    bool ManuallyPaused,
    string Status,
    string? LastError,
    long EmulatedMinutes,
    long? SteamPlaytimeMinutes,
    IReadOnlyList<GamePlaytime> EmulatedByGame,
    IReadOnlyList<DailyPlaytime> Daily,
    ConnectionCounters Counters,
    string? PinnedAchievement,
    AchievementProgress? Achievements)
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
        account.GoalHours,
        snapshot.ManuallyPaused,
        snapshot.Status.ToString(),
        snapshot.LastError,
        snapshot.EmulatedMinutes,
        snapshot.SteamPlaytimeMinutes,
        snapshot.EmulatedByGame,
        snapshot.Daily,
        snapshot.Counters,
        account.PinnedAchievement,
        snapshot.Achievements);
}

/// <summary>Pins the achievement to chase, or clears it when the name is empty.</summary>
public sealed record PinAchievementRequest(string? ApiName);

/// <summary>
/// Achievement list for one account. <paramref name="Ready"/> is false while
/// the worker is stopped or still fetching, which is a normal state rather
/// than an error.
/// </summary>
public sealed record AchievementListResponse(
    bool Ready,
    bool Connected,
    string? PinnedAchievement,
    IReadOnlyList<AchievementInfo> Achievements);

public sealed record CreateAccountRequest(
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
    double? GoalHours);

public sealed record UpdateAccountRequest(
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
    double? GoalHours);
