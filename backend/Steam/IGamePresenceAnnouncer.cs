using SteamKit2;

namespace Presence.Steam;

/// <summary>
/// Announces the "in-game" presence for the configured apps.
/// </summary>
public interface IGamePresenceAnnouncer
{
    void Announce(SteamClient client, SteamFriends friends);
}
