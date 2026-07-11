using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

public sealed record AccountDto(
    string Username,
    string? PersonaName,
    string? PersonaState,
    uint AppId,
    string? GameName,
    bool HasPassword,
    bool AutoStart,
    double HumanizeHours,
    string? WeeklySchedule,
    bool HasSharedSecret,
    double GoalHours,
    bool ManuallyPaused,
    string Status,
    string? LastError,
    long EmulatedMinutes,
    long? SteamPlaytimeMinutes,
    IReadOnlyList<GamePlaytime> EmulatedByGame,
    IReadOnlyList<DailyPlaytime> Daily,
    ConnectionCounters Counters)
{
    public static AccountDto From(AccountRecord account, AccountSnapshot snapshot) => new(
        account.Username,
        snapshot.PersonaName,
        snapshot.PersonaState,
        account.AppId,
        account.GameName ?? snapshot.ResolvedGameName,
        !string.IsNullOrEmpty(account.Password),
        account.AutoStart,
        account.HumanizeHoursPerDay,
        account.WeeklySchedule,
        !string.IsNullOrEmpty(account.SharedSecret),
        account.GoalHours,
        snapshot.ManuallyPaused,
        snapshot.Status.ToString(),
        snapshot.LastError,
        snapshot.EmulatedMinutes,
        snapshot.SteamPlaytimeMinutes,
        snapshot.EmulatedByGame,
        snapshot.Daily,
        snapshot.Counters);
}

public sealed record CreateAccountRequest(
    string? Username,
    string? Password,
    string? GuardCode,
    uint? AppId,
    string? GameName,
    bool? AutoStart,
    double? HumanizeHours,
    string? WeeklySchedule,
    string? SharedSecret,
    double? GoalHours);

public sealed record UpdateAccountRequest(
    string? Password,
    string? GuardCode,
    uint? AppId,
    string? GameName,
    bool? AutoStart,
    double? HumanizeHours,
    string? WeeklySchedule,
    string? SharedSecret,
    double? GoalHours);
