using System.Collections.Concurrent;
using Presence.Steam.Insights;

namespace Presence.Steam.Progress;

/// <summary>
/// Stops idling a borrowed game while someone else in the family plays it, so
/// its owner is not kicked, and resumes it once they stop. Only the account's
/// own family pushes reach it; a game the account owns is never held.
/// </summary>
internal sealed class FamilyHolds(TimeProvider clock)
{
    public static readonly TimeSpan BorrowedCacheTtl = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, (IReadOnlySet<uint> Apps, DateTimeOffset ReadAt)> _borrowed =
        new(StringComparer.OrdinalIgnoreCase);

    public static string PausedMessage(string gameName) =>
        $"Stopped idling {gameName}: a family member is playing it";

    public static string ResumedMessage(string gameName) =>
        $"Idling {gameName} again: the family member stopped playing";

    /// <summary>Idled apps someone else in the family is running right now.</summary>
    public static HashSet<uint> ContestedApps(IReadOnlyList<uint> idled, IReadOnlyList<FamilyPlay> running, ulong self) =>
        running
            .Where(play => play.MemberSteamId != self && idled.Contains(play.AppId))
            .Select(play => play.AppId)
            .ToHashSet();

    /// <summary>Applies the holds the last family push calls for; a silent Steam keeps them as they are.</summary>
    public async Task CheckAsync(IProgressAccount account)
    {
        ILiveAccount live = account.Live;
        HashSet<uint> contested = ContestedApps(live.IdledAppIds, account.FamilyRunningApps ?? [], live.SteamId);
        IReadOnlySet<uint> previous = account.HeldFamilyApps;
        HashSet<uint> hold = [];

        if (contested.Count > 0)
        {
            if (await BorrowedAsync(account).ConfigureAwait(false) is not { } borrowed)
            {
                return;
            }

            hold = contested.Where(borrowed.Contains).ToHashSet();
        }

        if (hold.SetEquals(previous))
        {
            return;
        }

        foreach (uint appId in hold.Except(previous))
        {
            live.AddEvent("warning", PausedMessage(live.NameOf(appId)));
        }

        foreach (uint appId in previous.Except(hold))
        {
            live.AddEvent("info", ResumedMessage(live.NameOf(appId)));
        }

        account.HoldFamilyApps(hold);
    }

    private async Task<IReadOnlySet<uint>?> BorrowedAsync(IProgressAccount account)
    {
        DateTimeOffset now = clock.GetUtcNow();
        string username = account.Live.Username;

        if (_borrowed.TryGetValue(username, out (IReadOnlySet<uint> Apps, DateTimeOffset ReadAt) cached)
            && now - cached.ReadAt < BorrowedCacheTtl)
        {
            return cached.Apps;
        }

        if (await FamilySharing.ReadAsync(account.Live).ConfigureAwait(false) is not { } family)
        {
            return null;
        }

        var borrowed = family.BorrowedIdledApps.Select(app => app.AppId).ToHashSet();
        _borrowed[username] = (borrowed, now);
        return borrowed;
    }
}
