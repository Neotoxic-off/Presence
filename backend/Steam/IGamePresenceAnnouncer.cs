using Presence.Accounts;
using SteamKit2;

namespace Presence.Steam;

/// <summary>
/// Announces the "in-game" presence for the configured apps.
/// </summary>
internal interface IGamePresenceAnnouncer
{
    /// <summary>Apps announced by the next <see cref="Announce"/>, primary first.</summary>
    IReadOnlyList<uint> AppIds { get; }

    /// <summary>
    /// Narrows (or restores) the announced apps — used when one of them reaches
    /// its goal and should stop collecting playtime, or when the account swaps
    /// its games while the session stays logged on.
    /// </summary>
    void SetApps(IReadOnlyList<uint> appIds);

    /// <summary>
    /// Replaces the rich presence tokens uploaded with the next announce. Null
    /// or empty = none.
    /// </summary>
    void SetRichPresence(IReadOnlyDictionary<string, string>? richPresence);

    /// <summary>
    /// Replaces the text shown as the game being played (a non-Steam shortcut
    /// entry sent with the real apps) from the next announce. Null = none.
    /// </summary>
    void SetCustomTitle(string? customTitle);

    /// <summary>
    /// Online state set by the next announce or clear. Auto keeps the
    /// schedule's Online while playing and Snooze on a break.
    /// </summary>
    void SetOnlineStatus(OnlineStatus status);

    void Announce(SteamClient client, SteamFriends friends);

    /// <summary>Clears the in-game presence without disconnecting.</summary>
    void ClearPresence(SteamClient client, SteamFriends friends);
}
