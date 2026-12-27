using Presence.Accounts;
using SteamKit2;

namespace Presence.Steam;

/// <summary>Why a session reconnects, which sets how long it waits.</summary>
internal enum ReconnectReason
{
    /// <summary>A dropped connection or a Steam outage.</summary>
    Transient,

    /// <summary>The account is in use somewhere else.</summary>
    SessionConflict,

    /// <summary>Steam refused the logon for too many attempts from this address.</summary>
    LogonThrottled,
}

/// <summary>The decisions a live Steam session takes on its callbacks and timers.</summary>
internal static class SessionRules
{
    private static readonly TimeSpan ConflictEpisodeGap = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan StableRecovery = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ConflictBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ThrottleBackoff = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ThrottleJitter = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Jitter = TimeSpan.FromSeconds(8);
    private const double MaxBackoffSeconds = 300;

    /// <summary>Logon results that mean the stored token is dead and must be deleted.</summary>
    public static bool IsTokenRejected(EResult result) =>
        result is EResult.InvalidPassword or EResult.AccessDenied or EResult.Expired;

    /// <summary>Steam itself did not answer (outage, maintenance, busy server): the token is fine, retry later.</summary>
    public static bool IsSteamUnavailable(EResult result) =>
        result is EResult.ServiceUnavailable or EResult.Busy or EResult.TryAnotherCM or EResult.Timeout;

    /// <summary>
    /// Steam limits logons per address: every account here shares one, and
    /// retrying soon only extends the limit.
    /// </summary>
    public static bool IsLogonThrottled(EResult result) =>
        result is EResult.RateLimitExceeded or EResult.AccountLoginDeniedThrottle;

    /// <summary>The account is simply in use somewhere else: a normal state, not an error.</summary>
    public static bool IsSessionConflict(EResult result) =>
        result is EResult.LoggedInElsewhere or EResult.LogonSessionReplaced;

    /// <summary>The error shown while Steam is down.</summary>
    public static string SteamUnavailableError(EResult result) => $"Steam unavailable: {result}, retrying";

    /// <summary>The error shown after Steam ended a session; null for a session conflict, a normal state.</summary>
    public static string? LoggedOffError(EResult result)
    {
        if (IsSessionConflict(result))
        {
            return null;
        }

        return IsSteamUnavailable(result) ? SteamUnavailableError(result) : $"Logged off: {result}";
    }

    /// <summary>A stable session of 15+ minutes since the last logon starts a new conflict episode.</summary>
    public static bool StartsNewConflictEpisode(DateTimeOffset lastLogonAt, DateTimeOffset now) =>
        now - lastLogonAt > ConflictEpisodeGap;

    /// <summary>A conflict episode closes once the presence held in-game for 90 uninterrupted seconds.</summary>
    public static bool IsRecoveryStable(DateTimeOffset inGameSince, DateTimeOffset now) =>
        now - inGameSince >= StableRecovery;

    /// <summary>
    /// Delay before the next connect, jitter excluded. A conflict waits at least
    /// 5 minutes: reconnecting fast just keeps kicking the other session. A
    /// throttled logon waits 30 minutes, as community reports of the limit
    /// suggest. A transient failure backs off exponentially, capped at 5 minutes.
    /// </summary>
    public static TimeSpan ReconnectDelay(TimeSpan baseDelay, ReconnectReason reason, int attempt) => reason switch
    {
        ReconnectReason.SessionConflict => baseDelay < ConflictBackoff ? ConflictBackoff : baseDelay,
        ReconnectReason.LogonThrottled => ThrottleBackoff,
        _ => TimeSpan.FromSeconds(Math.Min(baseDelay.TotalSeconds * Math.Pow(2, attempt - 1), MaxBackoffSeconds)),
    };

    /// <summary>
    /// The most random time added to <see cref="ReconnectDelay"/>, so many accounts
    /// do not reconnect in lockstep; throttled ones spread over half an hour.
    /// </summary>
    public static TimeSpan MaxJitter(ReconnectReason reason) =>
        reason == ReconnectReason.LogonThrottled ? ThrottleJitter : Jitter;

    /// <summary>
    /// A disconnect ends the worker when it is stopping, or when the app asked
    /// for it, unless only to log on again: a renewed refresh token, or a logon
    /// Steam left hanging.
    /// </summary>
    public static bool EndsSession(bool userInitiated, bool stopping, bool logOnAgain) =>
        stopping || (userInitiated && !logOnAgain);

    /// <summary>Online state for a roll in 0..99: mostly Online, sometimes Away, rarely Snooze.</summary>
    public static EPersonaState PersonaForRoll(int roll) => roll switch
    {
        < 68 => EPersonaState.Online,
        < 90 => EPersonaState.Away,
        _ => EPersonaState.Snooze,
    };

    /// <summary>The state an online status pins; null for Auto, which the schedule varies.</summary>
    public static EPersonaState? PinnedPersona(OnlineStatus status) => status switch
    {
        OnlineStatus.Online => EPersonaState.Online,
        OnlineStatus.Away => EPersonaState.Away,
        OnlineStatus.Invisible => EPersonaState.Invisible,
        OnlineStatus.Offline => EPersonaState.Offline,
        _ => null,
    };
}
