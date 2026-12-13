using SteamKit2;
using SteamKit2.Internal;
using SteamKit2.WebUI.Internal;

namespace Presence.Steam.Insights;

/// <summary>
/// One logged-on account as the insights see it: the Steam unified-message calls
/// they make, plus the account's activity log and Discord. Each call answers null
/// (or a failed <see cref="EResult"/>) when Steam does not answer OK.
/// </summary>
internal interface ILiveAccount
{
    string Username { get; }

    ulong SteamId { get; }

    /// <summary>The announced game and the extra ones: what this account idles.</summary>
    IReadOnlyList<uint> IdledAppIds { get; }

    /// <summary>Wallet currency code (e.g. EUR), null until Steam sends the wallet.</summary>
    string? WalletCurrency { get; }

    string NameOf(uint appId);

    /// <summary>Persona name of a friend or family member, null when the session does not know it.</summary>
    string? PersonaNameOf(ulong steamId);

    void AddEvent(string level, string message);

    void Notify(
        string title,
        string description,
        uint color,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null);

    Task<CAuthentication_RefreshToken_Enumerate_Response?> EnumerateTokensAsync();

    Task<EResult> RevokeTokenAsync(ulong tokenId);

    Task<CCredentials_GetSteamGuardDetails_Response?> GetSteamGuardDetailsAsync();

    Task<CTwoFactor_Status_Response?> GetTwoFactorStatusAsync();

    /// <summary>When the password and email last changed, and the password was last reset.</summary>
    Task<CCredentials_LastCredentialChangeTime_Response?> GetCredentialChangeTimesAsync();

    Task<CPlayer_GetPrivacySettings_Response?> GetPrivacySettingsAsync();

    /// <summary>Asks Steam to rename the profile; the new name comes back as a persona update.</summary>
    void SetPersonaName(string name);

    Task<long?> GetPointsBalanceAsync();

    /// <summary>One page of Points Shop items; <paramref name="definitionIds"/> narrows it to those items.</summary>
    Task<CLoyaltyRewards_QueryRewardItems_Response?> QueryRewardItemsAsync(string? cursor, IReadOnlyList<uint> definitionIds);

    /// <summary>Redeems an item with an expected cost of 0, so Steam refuses it rather than spend points.</summary>
    Task<EResult> RedeemFreeItemAsync(uint definitionId);

    /// <summary>One page of the Steam Community inventory (app 753, context 6) from <paramref name="startAssetId"/>.</summary>
    Task<CEcon_GetInventoryItemsWithDescriptions_Response?> GetCommunityInventoryPageAsync(ulong startAssetId);

    Task<CFamilyGroups_GetFamilyGroupForUser_Response?> GetFamilyGroupForUserAsync();

    Task<CFamilyGroups_GetFamilyGroup_Response?> GetFamilyGroupAsync(ulong familyGroupId);

    Task<CFamilyGroups_GetSharedLibraryApps_Response?> GetSharedLibraryAppsAsync(ulong familyGroupId);

    /// <summary>Store items (name, best price) of <paramref name="appIds"/> in the account's own country.</summary>
    Task<SteamKit2.Internal.CStoreBrowse_GetItems_Response?> GetStoreItemsAsync(IReadOnlyList<uint> appIds);

    /// <summary>The owned games with their names, total and two-week playtime and last-played time.</summary>
    Task<CPlayer_GetOwnedGames_Response?> GetOwnedGamesAsync();
}

/// <summary>The accounts with a live worker, and their logged-on sessions.</summary>
internal interface ILiveAccounts
{
    IReadOnlyList<string> RunningUsernames { get; }

    /// <summary>The account's session, null when it is stopped or not logged on.</summary>
    ILiveAccount? FindLive(string username);
}
