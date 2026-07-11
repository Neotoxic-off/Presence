using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

public sealed record AccountDto(
    string Username,
    string? PersonaName,
    uint AppId,
    string? GameName,
    bool HasPassword,
    bool AutoStart,
    double HumanizeHours,
    string? WeeklySchedule,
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
        account.AppId,
        account.GameName,
        !string.IsNullOrEmpty(account.Password),
        account.AutoStart,
        account.HumanizeHoursPerDay,
        account.WeeklySchedule,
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
    string? WeeklySchedule);

public sealed record UpdateAccountRequest(
    string? Password,
    string? GuardCode,
    uint? AppId,
    string? GameName,
    bool? AutoStart,
    double? HumanizeHours,
    string? WeeklySchedule);
