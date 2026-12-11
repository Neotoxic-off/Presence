using Presence.Accounts;
using Presence.Authentication;

namespace Presence.Steam;

/// <summary>A refresh token that expires soon: when, and how long is left.</summary>
internal sealed record TokenExpiryWarning(DateTimeOffset Expiry, TimeSpan Remaining);

/// <summary>
/// Once a day, reads the stored refresh token's JWT expiry and warns once when
/// it expires within 7 days. A renewed token arms the warning again.
/// </summary>
internal sealed class TokenExpiryCheck
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);
    private static readonly TimeSpan WarnWithin = TimeSpan.FromDays(7);

    private DateTimeOffset _lastCheck = DateTimeOffset.MinValue;
    private bool _warned;

    /// <summary>The warning to send now, if any; <paramref name="loadToken"/> is read only when a check is due.</summary>
    public TokenExpiryWarning? Check(DateTimeOffset now, Func<string?> loadToken)
    {
        if (now - _lastCheck < CheckEvery)
        {
            return null;
        }

        _lastCheck = now;

        if (SteamTokens.GetExpiry(loadToken()) is not { } expiry)
        {
            return null;
        }

        TimeSpan remaining = expiry - now;

        if (remaining > WarnWithin)
        {
            _warned = false; // token was renewed since the last warning
            return null;
        }

        if (_warned)
        {
            return null;
        }

        _warned = true;
        return new TokenExpiryWarning(expiry, remaining);
    }

    /// <summary>What the owner should do: nothing when the stored secrets let re-auth run alone.</summary>
    public static string ActionFor(AccountRecord account) =>
        !string.IsNullOrEmpty(account.Password) && !string.IsNullOrEmpty(account.SharedSecret)
            ? "Password + shared secret are stored — re-auth will happen automatically."
            : "Set a password (and ideally a shared secret) so re-auth can happen without you.";
}
