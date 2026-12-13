using Presence.Accounts;
using SteamKit2;

namespace Presence.Steam.Progress;

/// <summary>
/// Announces the worker's apps minus the ones held for the family: a borrowed
/// game its owner (or another member) is playing. The worker keeps setting its
/// full list; the held apps come back as soon as the hold is lifted.
/// </summary>
internal sealed class FamilyHoldAnnouncer(IGamePresenceAnnouncer inner) : IGamePresenceAnnouncer
{
    private IReadOnlyList<uint> _apps = inner.AppIds;
    private HashSet<uint> _held = [];

    /// <summary>The apps the worker set, held ones included.</summary>
    public IReadOnlyList<uint> AppIds => _apps;

    public IReadOnlySet<uint> Held => _held;

    public void SetApps(IReadOnlyList<uint> appIds)
    {
        _apps = appIds.ToArray();
        inner.SetApps(Announced());
    }

    public void Hold(IReadOnlySet<uint> appIds)
    {
        _held = appIds.ToHashSet();
        inner.SetApps(Announced());
    }

    public void SetRichPresence(IReadOnlyDictionary<string, string>? richPresence) => inner.SetRichPresence(richPresence);

    public void SetCustomTitle(string? customTitle) => inner.SetCustomTitle(customTitle);

    public void SetOnlineStatus(OnlineStatus status) => inner.SetOnlineStatus(status);

    public void Announce(SteamClient client, SteamFriends friends) => inner.Announce(client, friends);

    public void ClearPresence(SteamClient client, SteamFriends friends) => inner.ClearPresence(client, friends);

    /// <summary>The given apps minus the held ones.</summary>
    public uint[] Unheld(IEnumerable<uint> appIds) => appIds.Where(appId => !_held.Contains(appId)).ToArray();

    private uint[] Announced() => Unheld(_apps);
}
