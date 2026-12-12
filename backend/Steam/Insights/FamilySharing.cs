using System.Globalization;
using SteamKit2.Internal;

namespace Presence.Steam.Insights;

internal sealed record FamilyReport(
    bool InFamily,
    string? Name,
    IReadOnlyList<FamilyMember> Members,
    int SharedAppCount,
    IReadOnlyList<BorrowedApp> BorrowedIdledApps);

internal sealed record FamilyMember(string SteamId, string? Name, string Role);

/// <summary>An idled app this account does not own but borrows from <c>OwnerSteamId</c>.</summary>
internal sealed record BorrowedApp(uint AppId, string OwnerSteamId);

/// <summary>
/// The Steam Family of an account and what it shares. Idling a borrowed game
/// takes it from its owner, so those are called out.
/// </summary>
internal static class FamilySharing
{
    public static readonly FamilyReport NotInFamily = new(false, null, [], 0, []);

    /// <summary>The family, or null when Steam does not answer.</summary>
    public static async Task<FamilyReport?> ReadAsync(ILiveAccount account)
    {
        if (await account.GetFamilyGroupForUserAsync().ConfigureAwait(false) is not { } membership)
        {
            return null;
        }

        if (membership.is_not_member_of_any_group || membership.family_groupid == 0)
        {
            return NotInFamily;
        }

        CFamilyGroups_GetFamilyGroup_Response? group = membership.family_group
            ?? await account.GetFamilyGroupAsync(membership.family_groupid).ConfigureAwait(false);
        // Without the library, "nothing borrowed" would be a guess.
        if (await account.GetSharedLibraryAppsAsync(membership.family_groupid).ConfigureAwait(false) is not { } library)
        {
            return null;
        }

        return Build(account, group, library);
    }

    public static FamilyReport Build(
        ILiveAccount account,
        CFamilyGroups_GetFamilyGroup_Response? group,
        CFamilyGroups_GetSharedLibraryApps_Response? library)
    {
        List<CFamilyGroups_GetSharedLibraryApps_Response.SharedApp> shared = SharedWith(account.SteamId, library);

        return new FamilyReport(
            true,
            string.IsNullOrWhiteSpace(group?.name) ? null : group.name,
            (group?.members ?? [])
                .Select(member => new FamilyMember(
                    member.steamid.ToString(CultureInfo.InvariantCulture),
                    account.PersonaNameOf(member.steamid),
                    RoleOf(member.role)))
                .ToList(),
            shared.Count,
            BorrowedIdled(account.IdledAppIds, shared));
    }

    public static string RoleOf(EFamilyGroupRole role) => role switch
    {
        EFamilyGroupRole.k_EFamilyGroupRole_Adult => "adult",
        EFamilyGroupRole.k_EFamilyGroupRole_Child => "child",
        _ => "member",
    };

    /// <summary>Message of the logon warning about one borrowed app.</summary>
    public static string BorrowedMessage(string gameName) =>
        $"{gameName} is borrowed from the family — idling it blocks the owner";

    /// <summary>Apps the family lends this account: shared, and none of their owners is the account.</summary>
    private static List<CFamilyGroups_GetSharedLibraryApps_Response.SharedApp> SharedWith(
        ulong steamId,
        CFamilyGroups_GetSharedLibraryApps_Response? library) =>
        (library?.apps ?? [])
            .Where(app => app.exclude_reason == ESharedLibraryExcludeReason.k_ESharedLibrary_Included
                && !app.owner_steamids.Contains(steamId))
            .ToList();

    private static List<BorrowedApp> BorrowedIdled(
        IReadOnlyList<uint> idled,
        List<CFamilyGroups_GetSharedLibraryApps_Response.SharedApp> shared) =>
        shared
            .Where(app => idled.Contains(app.appid))
            .Select(app => new BorrowedApp(
                app.appid,
                app.owner_steamids.FirstOrDefault().ToString(CultureInfo.InvariantCulture)))
            .ToList();
}
