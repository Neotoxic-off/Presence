using System.Globalization;
using SteamKit2;
using SteamKit2.Internal;
using RefreshTokenDescription = SteamKit2.Internal.CAuthentication_RefreshToken_Enumerate_Response.RefreshTokenDescription;
using TokenUsageEvent = SteamKit2.Internal.CAuthentication_RefreshToken_Enumerate_Response.TokenUsageEvent;

namespace Presence.Steam.Insights;

internal sealed record SecurityReport(string SteamGuard, IReadOnlyList<SignInSession> Sessions);

/// <summary>One refresh token of the account: a device signed in to Steam.</summary>
internal sealed record SignInSession(
    string Id,
    string DeviceName,
    string Platform,
    string? LastSeen,
    string? Location,
    bool IsPresence);

internal enum RevokeOutcome
{
    Revoked,
    UnknownSession,
    PresenceSession,
    Failed,
}

/// <summary>Steam Guard state and signed-in devices of one account.</summary>
internal static class AccountSecurity
{
    /// <summary>Steam's page listing the devices signed in to the account, where one can be revoked.</summary>
    public const string DevicesUrl = "https://store.steampowered.com/account/authorizeddevices";

    public const string Mobile = "mobile";
    public const string Email = "email";
    public const string None = "none";
    public const string Unknown = "unknown";

    /// <summary>TwoFactor.QueryStatus state of an account with an active mobile authenticator.</summary>
    private const uint AuthenticatorActive = 1;

    /// <summary>The panel, or null when Steam does not list the sessions.</summary>
    public static async Task<SecurityReport?> ReadAsync(ILiveAccount account)
    {
        if (await account.EnumerateTokensAsync().ConfigureAwait(false) is not { } tokens)
        {
            return null;
        }

        string steamGuard = await account.GetSteamGuardDetailsAsync().ConfigureAwait(false) is { } details
            ? SteamGuardOf(details)
            : SteamGuardOf(await account.GetTwoFactorStatusAsync().ConfigureAwait(false));

        return new SecurityReport(steamGuard, SessionsOf(tokens));
    }

    public static string SteamGuardOf(CCredentials_GetSteamGuardDetails_Response details) =>
        details.is_twofactor_enabled ? Mobile : details.is_steamguard_enabled ? Email : None;

    /// <summary>The fallback status tells a mobile authenticator apart, but not e-mail codes from none.</summary>
    public static string SteamGuardOf(CTwoFactor_Status_Response? status) =>
        status?.state == AuthenticatorActive ? Mobile : Unknown;

    /// <summary>Most recently seen first.</summary>
    public static IReadOnlyList<SignInSession> SessionsOf(CAuthentication_RefreshToken_Enumerate_Response tokens) =>
        tokens.refresh_tokens
            .OrderByDescending(LastSeenSeconds)
            .Select(token => SessionOf(token, tokens.requesting_token))
            .ToList();

    /// <summary><paramref name="presenceTokenId"/> is the token of the session that asked: Presence's own.</summary>
    public static SignInSession SessionOf(RefreshTokenDescription token, ulong presenceTokenId)
    {
        string platform = PlatformOf(token.platform_type);
        uint lastSeen = LastSeenSeconds(token);

        return new SignInSession(
            token.token_id.ToString(CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(token.token_description) ? platform : token.token_description,
            platform,
            lastSeen == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(lastSeen).ToString("O", CultureInfo.InvariantCulture),
            LocationOf(token.last_seen),
            token.token_id == presenceTokenId);
    }

    public static string PlatformOf(EAuthTokenPlatformType platform) => platform switch
    {
        EAuthTokenPlatformType.k_EAuthTokenPlatformType_SteamClient => "Steam client",
        EAuthTokenPlatformType.k_EAuthTokenPlatformType_WebBrowser => "Web browser",
        EAuthTokenPlatformType.k_EAuthTokenPlatformType_MobileApp => "Steam mobile app",
        _ => "Unknown device",
    };

    /// <summary>
    /// Revokes one sign-in. Presence's own token is refused, and so is every
    /// token while Steam does not say which one is Presence's: either could cut
    /// this app off.
    /// </summary>
    public static async Task<RevokeOutcome> RevokeAsync(ILiveAccount account, string id)
    {
        if (!ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out ulong tokenId))
        {
            return RevokeOutcome.UnknownSession;
        }

        if (await account.EnumerateTokensAsync().ConfigureAwait(false) is not { } tokens)
        {
            return RevokeOutcome.Failed;
        }

        if (tokens.refresh_tokens.All(token => token.token_id != tokenId))
        {
            return RevokeOutcome.UnknownSession;
        }

        if (tokens.requesting_token == 0 || tokens.requesting_token == tokenId)
        {
            return RevokeOutcome.PresenceSession;
        }

        return await account.RevokeTokenAsync(tokenId).ConfigureAwait(false) == EResult.OK
            ? RevokeOutcome.Revoked
            : RevokeOutcome.Failed;
    }

    /// <summary>
    /// Sign-ins whose token was not there at the previous check. The first check
    /// of an account (<paramref name="known"/> null) only records the baseline,
    /// and Presence's own token never counts: a renewal gives it a new id.
    /// </summary>
    public static IReadOnlyList<SignInSession> NewSignIns(
        IReadOnlySet<ulong>? known,
        CAuthentication_RefreshToken_Enumerate_Response tokens) =>
        known is null
            ? []
            : tokens.refresh_tokens
                .Where(token => token.token_id != tokens.requesting_token && !known.Contains(token.token_id))
                .Select(token => SessionOf(token, tokens.requesting_token))
                .ToList();

    public static string NewSignInMessage(SignInSession session) =>
        $"New sign-in — {session.DeviceName} ({session.Location ?? session.Platform})";

    /// <summary>Device, type and, when Steam knows it, the place of a sign-in.</summary>
    public static IReadOnlyList<(string Name, string Value)> SignInFields(SignInSession session) =>
        session.Location is { } location
            ? [("Device", session.DeviceName), ("Type", session.Platform), ("Location", location)]
            : [("Device", session.DeviceName), ("Type", session.Platform)];

    private static uint LastSeenSeconds(RefreshTokenDescription token) =>
        token.last_seen is { time: > 0 } usage ? usage.time : token.time_updated;

    private static string? LocationOf(TokenUsageEvent? usage)
    {
        string[] parts = new[] { usage?.city, usage?.state, usage?.country }
            .OfType<string>()
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .ToArray();

        return parts.Length == 0 ? null : string.Join(", ", parts);
    }
}
