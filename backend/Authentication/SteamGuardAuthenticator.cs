using System.Security.Cryptography;
using Serilog;
using SteamKit2.Authentication;

namespace Presence.Authentication;

/// <summary>
/// Headless Steam Guard handler. Priority: TOTP from the account's shared
/// secret (maFile), then a one-shot guard code, then mobile approval.
/// </summary>
internal sealed class SteamGuardAuthenticator : IAuthenticator
{
    private const string Alphabet = "23456789BCDFGHJKMNPQRTVWXY";

    private readonly string? _sharedSecret;
    private readonly string? _guardCode;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private int _totpAttempts;

    public SteamGuardAuthenticator(string? sharedSecret, string? guardCode, ILogger logger)
        : this(sharedSecret, guardCode, TimeProvider.System, logger)
    {
    }

    public SteamGuardAuthenticator(string? sharedSecret, string? guardCode, TimeProvider clock, ILogger logger)
    {
        _sharedSecret = sharedSecret;
        _guardCode = guardCode;
        _clock = clock;
        _logger = logger;
    }

    public Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect)
    {
        if (!string.IsNullOrWhiteSpace(_sharedSecret) && _totpAttempts < 3)
        {
            _totpAttempts++;
            try
            {
                string code = GenerateTotpCode(_sharedSecret.Trim(), _clock.GetUtcNow());
                _logger.Information("Generated Steam Guard TOTP code (attempt {Attempt})", _totpAttempts);
                return Task.FromResult(code);
            }
            catch (FormatException)
            {
                _logger.Error("Shared secret is not valid base64 — falling back to guard code");
            }
        }

        return ResolveCode("Steam Guard mobile code required", previousCodeWasIncorrect);
    }

    public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) =>
        ResolveCode($"Steam Guard email code required (sent to {email})", previousCodeWasIncorrect);

    public Task<bool> AcceptDeviceConfirmationAsync()
    {
        _logger.Information("Waiting for confirmation in the Steam mobile app (or set a guard code / shared secret)");
        return Task.FromResult(true);
    }

    private Task<string> ResolveCode(string prompt, bool previousCodeWasIncorrect)
    {
        if (previousCodeWasIncorrect || string.IsNullOrWhiteSpace(_guardCode))
        {
            _logger.Error("{Prompt} — set a fresh guard code and start again", prompt);
            throw new InvalidOperationException(prompt);
        }

        return Task.FromResult(_guardCode.Trim());
    }

    private static string GenerateTotpCode(string sharedSecretBase64, DateTimeOffset now)
    {
        byte[] key = Convert.FromBase64String(sharedSecretBase64);
        byte[] timeBytes = BitConverter.GetBytes(now.ToUnixTimeSeconds() / 30);

        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(timeBytes);
        }

        // Steam Guard codes are defined by Steam as HMAC-SHA1 over the 30 s time step.
        byte[] hash = HMACSHA1.HashData(key, timeBytes);

        int start = hash[19] & 0x0F;
        uint fullCode = (uint)(((hash[start] & 0x7F) << 24)
            | (hash[start + 1] << 16)
            | (hash[start + 2] << 8)
            | hash[start + 3]);

        char[] code = new char[5];

        for (int index = 0; index < 5; index++)
        {
            code[index] = Alphabet[(int)(fullCode % (uint)Alphabet.Length)];
            fullCode /= (uint)Alphabet.Length;
        }

        return new string(code);
    }
}
