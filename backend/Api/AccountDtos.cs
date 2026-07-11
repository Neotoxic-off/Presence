using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

public sealed record AccountDto(
    string Username,
    uint AppId,
    string? GameName,
    bool HasPassword,
    bool AutoStart,
    string Status,
    string? LastError,
    long EmulatedMinutes,
    long? SteamPlaytimeMinutes)
{
    public static AccountDto From(AccountRecord account, AccountSnapshot snapshot) => new(
        account.Username,
        account.AppId,
        account.GameName,
        !string.IsNullOrEmpty(account.Password),
        account.AutoStart,
        snapshot.Status.ToString(),
        snapshot.LastError,
        snapshot.EmulatedMinutes,
        snapshot.SteamPlaytimeMinutes);
}

public sealed record CreateAccountRequest(
    string? Username,
    string? Password,
    string? GuardCode,
    uint? AppId,
    string? GameName,
    bool? AutoStart);

public sealed record UpdateAccountRequest(
    string? Password,
    string? GuardCode,
    uint? AppId,
    string? GameName,
    bool? AutoStart);
