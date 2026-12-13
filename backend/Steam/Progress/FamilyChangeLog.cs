using Presence.Notifications;
using Presence.Steam.Insights;
using SteamKit2.Internal;

namespace Presence.Steam.Progress;

/// <summary>
/// Tells about changes in the account's own Steam Family: members joining or
/// leaving, invites, and family or sharing settings. The first read of an
/// account only records where the log stands.
/// </summary>
internal sealed class FamilyChangeLog(AccountIdStore seen)
{
    public const string FamilyUrl = "https://store.steampowered.com/account/familymanagement";
    public const int MaxNotificationsPerCheck = 5;

    public async Task CheckAsync(IProgressAccount account)
    {
        ILiveAccount live = account.Live;

        if (await live.GetFamilyGroupForUserAsync().ConfigureAwait(false) is not { is_not_member_of_any_group: false } membership
            || membership.family_groupid == 0
            || await account.GetFamilyChangeLogAsync(membership.family_groupid).ConfigureAwait(false) is not { } log)
        {
            return;
        }

        ulong? since = seen.Get(live.Username) is { Count: > 0 } known ? known.Max() : null;
        ulong newest = Math.Max(since ?? 0, log.changes.Select(change => change.timestamp).DefaultIfEmpty().Max());

        if (since is { } last)
        {
            NotifyNew(live, log.changes.Where(change => change.timestamp > last));
        }

        if (since != newest)
        {
            await seen.SetAsync(live.Username, [newest]).ConfigureAwait(false);
        }
    }

    /// <summary>What the change means for the family, or null for one not worth telling.</summary>
    public static string? Describe(CFamilyGroups_GetChangeLog_Response.Change change, string actor) => change.type switch
    {
        EFamilyGroupChangeLogType.k_JoinedFamilyGroup => $"{actor} joined the family",
        EFamilyGroupChangeLogType.k_AccountRemoved => $"A member left the family (by {actor})",
        EFamilyGroupChangeLogType.k_AccountInvited => $"{actor} invited someone to the family",
        EFamilyGroupChangeLogType.k_FamilyGroupModified => $"{actor} changed the family details",
        EFamilyGroupChangeLogType.k_FamilyGroupDeleted => $"{actor} deleted the family",
        EFamilyGroupChangeLogType.k_ParentalSettingsEnabled
            or EFamilyGroupChangeLogType.k_ParentalSettingsDisabled
            or EFamilyGroupChangeLogType.k_ParentalSettingsChanged => $"{actor} changed the family's sharing or parental settings",
        _ => null,
    };

    private static void NotifyNew(ILiveAccount live, IEnumerable<CFamilyGroups_GetChangeLog_Response.Change> changes)
    {
        IEnumerable<string> messages = changes
            .OrderBy(change => change.timestamp)
            .Select(change => Describe(change, live.PersonaNameOf(change.actor_steamid) ?? "A member"))
            .OfType<string>()
            .Take(MaxNotificationsPerCheck);

        foreach (string message in messages)
        {
            live.AddEvent("info", message);
            live.Notify("Family change", $"{message}.", DiscordNotifier.Pink, titleUrl: FamilyUrl);
        }
    }
}
