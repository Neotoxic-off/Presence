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
    string? LastError)
{
    public static AccountDto From(AccountRecord account, WorkerStatus status, string? lastError) => new(
        account.Username,
        account.AppId,
        account.GameName,
        !string.IsNullOrEmpty(account.Password),
        account.AutoStart,
        status.ToString(),
        lastError);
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
