using Serilog;
using SteamKit2.Authentication;

namespace Presence.Authentication;

/// <summary>
/// Headless Steam Guard handler: uses the STEAM_GUARD_CODE value when provided,
/// otherwise waits for approval in the Steam mobile app.
/// </summary>
public sealed class SteamGuardAuthenticator : IAuthenticator
{
    private readonly string? _guardCode;
    private readonly ILogger _logger;

    public SteamGuardAuthenticator(string? guardCode, ILogger logger)
    {
        _guardCode = guardCode;
        _logger = logger;
    }

    public Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect) =>
        ResolveCode("Steam Guard mobile code required", previousCodeWasIncorrect);

    public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) =>
        ResolveCode($"Steam Guard email code required (sent to {email})", previousCodeWasIncorrect);

    public Task<bool> AcceptDeviceConfirmationAsync()
    {
        _logger.Information("Waiting for confirmation in the Steam mobile app (or set STEAM_GUARD_CODE)");
        return Task.FromResult(true);
    }

    private Task<string> ResolveCode(string prompt, bool previousCodeWasIncorrect)
    {
        if (previousCodeWasIncorrect || string.IsNullOrWhiteSpace(_guardCode))
        {
            _logger.Error("{Prompt} — set a fresh STEAM_GUARD_CODE and restart the container", prompt);
            throw new InvalidOperationException(prompt);
        }

        return Task.FromResult(_guardCode.Trim());
    }
}
