using SteamKit2;

namespace Presence.Steam;

/// <summary>
/// Announces the "in-game" presence for the configured apps.
/// </summary>
public interface IGamePresenceAnnouncer
{
    void Announce(SteamClient client, SteamFriends friends);

    /// <summary>Clears the in-game presence without disconnecting.</summary>
    void ClearPresence(SteamClient client, SteamFriends friends);
}
