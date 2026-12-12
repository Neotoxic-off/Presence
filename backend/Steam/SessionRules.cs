using Presence.Accounts;
using SteamKit2;

namespace Presence.Steam;

/// <summary>The decisions a live Steam session takes on its callbacks and timers.</summary>
internal static class SessionRules
{
    private static readonly TimeSpan ConflictEpisodeGap = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ConnectNoticeGap = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StableRecovery = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ConflictBackoff = TimeSpan.FromMinutes(5);
    private const double MaxBackoffSeconds = 300;

    /// <summary>Logon results that mean the stored token is dead and must be deleted.</summary>
    public static bool IsTokenRejected(EResult result) =>
        result is EResult.InvalidPassword or EResult.AccessDenied or EResult.Expired;

    /// <summary>The account is simply in use somewhere else: a normal state, not an error.</summary>
    public static bool IsSessionConflict(EResult result) =>
        result is EResult.LoggedInElsewhere or EResult.LogonSessionReplaced;

    /// <summary>A stable session of 15+ minutes since the last logon starts a new conflict episode.</summary>
    public static bool StartsNewConflictEpisode(DateTimeOffset lastLogonAt, DateTimeOffset now) =>
        now - lastLogonAt > ConflictEpisodeGap;

    /// <summary>Rate limit of the "connected" notice: a flapping connection would flood the webhook.</summary>
    public static bool IsConnectNoticeDue(DateTimeOffset lastNotice, DateTimeOffset now) =>
        now - lastNotice > ConnectNoticeGap;

    /// <summary>A conflict episode closes once the presence held in-game for 90 uninterrupted seconds.</summary>
    public static bool IsRecoveryStable(DateTimeOffset inGameSince, DateTimeOffset now) =>
        now - inGameSince >= StableRecovery;

    /// <summary>
    /// Delay before the next connect, jitter excluded. A conflict waits at least
    /// 5 minutes: reconnecting fast just keeps kicking the other session. A
    /// transient failure backs off exponentially, capped at 5 minutes.
    /// </summary>
    public static TimeSpan ReconnectDelay(TimeSpan baseDelay, bool sessionConflict, int attempt)
    {
        if (sessionConflict)
        {
            return baseDelay < ConflictBackoff ? ConflictBackoff : baseDelay;
        }

        return TimeSpan.FromSeconds(Math.Min(baseDelay.TotalSeconds * Math.Pow(2, attempt - 1), MaxBackoffSeconds));
    }

    /// <summary>
    /// A disconnect ends the worker when it is stopping, or when the app asked
    /// for it, unless only to log on again with a renewed refresh token.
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
