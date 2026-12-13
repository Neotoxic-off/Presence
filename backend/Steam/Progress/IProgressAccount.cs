using Presence.Steam.Insights;
using SteamKit2.Internal;

namespace Presence.Steam.Progress;

/// <summary>A family member playing a family app right now, as Steam pushed it.</summary>
internal sealed record FamilyPlay(uint AppId, ulong MemberSteamId);

/// <summary>
/// One logged-on account as the progress features see it: level and badges,
/// family watch, discovery queue, privacy and player counts. Each call answers
/// null (or false) when Steam does not answer OK.
/// </summary>
internal interface IProgressAccount
{
    ILiveAccount Live { get; }

    /// <summary>What the card farmer read from the badge pages on its last check; null when it has not.</summary>
    BadgeSnapshot? FarmerBadges { get; }

    /// <summary>Family apps running at the last push from Steam; null until one arrives.</summary>
    IReadOnlyList<FamilyPlay>? FamilyRunningApps { get; }

    /// <summary>One badges page, signed in as the account; null when it could not be opened.</summary>
    Task<string?> ReadBadgePageAsync(int page, CancellationToken cancellationToken);

    /// <summary>The player level, and this app's badges when <paramref name="appId"/> is not 0.</summary>
    Task<CPlayer_GetGameBadgeLevels_Response?> GetGameBadgeLevelsAsync(uint appId);

    Task<CPlayer_GetCommunityBadgeProgress_Response?> GetCommunityBadgeProgressAsync(int badgeId);

    Task<CFamilyGroups_GetChangeLog_Response?> GetFamilyChangeLogAsync(ulong familyGroupId);

    Task<CStore_GetDiscoveryQueue_Response?> GetDiscoveryQueueAsync();

    Task<bool> SkipDiscoveryQueueItemAsync(uint appId);

    Task<CPrivacySettings?> GetPrivacySettingsAsync();

    Task<uint?> GetCurrentPlayersAsync(uint appId);

    /// <summary>Apps the worker holds back for the family right now.</summary>
    IReadOnlySet<uint> HeldFamilyApps { get; }

    /// <summary>Stops announcing these apps until the next call; an empty set resumes them all.</summary>
    void HoldFamilyApps(IReadOnlySet<uint> appIds);
}

/// <summary>The accounts with a live worker, and their progress view.</summary>
internal interface IProgressAccounts
{
    IReadOnlyList<string> RunningUsernames { get; }

    /// <summary>The account's session, null when it is stopped or not logged on.</summary>
    IProgressAccount? FindProgress(string username);
}
