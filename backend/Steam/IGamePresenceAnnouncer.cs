using SteamKit2;

namespace Presence.Steam;

/// <summary>
/// Announces the "in-game" presence for the configured apps.
/// </summary>
public interface IGamePresenceAnnouncer
{
    /// <summary>Apps announced by the next <see cref="Announce"/>, primary first.</summary>
    IReadOnlyList<uint> AppIds { get; }

    /// <summary>
    /// Narrows (or restores) the announced apps — used when one of them reaches
    /// its goal and should stop collecting playtime.
    /// </summary>
    void SetApps(IReadOnlyList<uint> appIds);

    void Announce(SteamClient client, SteamFriends friends);

    /// <summary>Clears the in-game presence without disconnecting.</summary>
    void ClearPresence(SteamClient client, SteamFriends friends);
}
