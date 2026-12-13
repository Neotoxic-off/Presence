using Presence.Steam.Insights;
using SteamKit2;
using SteamKit2.Internal;
using SteamKit2.WebUI.Internal;

namespace Presence.Tests;

/// <summary>A logged-on account whose Steam answers each test sets, recording what was asked.</summary>
internal sealed class FakeLiveAccount : ILiveAccount
{
    public const ulong Self = 76561198000000001;

    public string Username { get; init; } = "alice";

    public ulong SteamId => Self;

    public IReadOnlyList<uint> IdledAppIds { get; set; } = [730];

    public string? WalletCurrency { get; set; }

    public Dictionary<ulong, string> Personas { get; } = [];

    public List<(string Level, string Message)> Events { get; } = [];

    public List<(string Title, string Description, uint Color)> Notifications { get; } = [];

    public List<IReadOnlyList<(string Name, string Value)>?> NotificationFields { get; } = [];

    public List<string?> NotificationUrls { get; } = [];

    public CAuthentication_RefreshToken_Enumerate_Response? Tokens { get; set; }

    public int TokenReads { get; private set; }

    public List<ulong> Revoked { get; } = [];

    public EResult RevokeResult { get; set; } = EResult.OK;

    public CCredentials_GetSteamGuardDetails_Response? SteamGuard { get; set; }

    public CTwoFactor_Status_Response? TwoFactor { get; set; }

    public long? PointsBalance { get; set; }

    public CCredentials_LastCredentialChangeTime_Response? CredentialTimes { get; set; }

    public CPlayer_GetPrivacySettings_Response? Privacy { get; set; }

    public List<string> Renames { get; } = [];

    /// <summary>The whole shop, answered as one page; null = Steam silent.</summary>
    public List<LoyaltyRewardDefinition>? ShopItems { get; set; }

    /// <summary>Whole-shop listings asked for, re-reads of single items left out.</summary>
    public int ShopReads { get; private set; }

    /// <summary>Cost Steam reports when one item is re-read, when it differs from the listing.</summary>
    public Dictionary<uint, long> CurrentCosts { get; } = [];

    public List<uint> Redeemed { get; } = [];

    public EResult RedeemResult { get; set; } = EResult.OK;

    /// <summary>Inventory pages answered in order; past the last one Steam is silent.</summary>
    public List<CEcon_GetInventoryItemsWithDescriptions_Response> InventoryPages { get; } = [];

    public int InventoryReads { get; private set; }

    public CFamilyGroups_GetFamilyGroupForUser_Response? Membership { get; set; }

    public CFamilyGroups_GetFamilyGroup_Response? Group { get; set; }

    public CFamilyGroups_GetSharedLibraryApps_Response? Library { get; set; }

    public string NameOf(uint appId) => $"Game {appId}";

    public string? PersonaNameOf(ulong steamId) => Personas.GetValueOrDefault(steamId);

    public void AddEvent(string level, string message) => Events.Add((level, message));

    public void Notify(
        string title,
        string description,
        uint color,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null)
    {
        Notifications.Add((title, description, color));
        NotificationFields.Add(fields);
        NotificationUrls.Add(titleUrl);
    }

    public Task<CAuthentication_RefreshToken_Enumerate_Response?> EnumerateTokensAsync()
    {
        TokenReads++;
        return Task.FromResult(Tokens);
    }

    public Task<EResult> RevokeTokenAsync(ulong tokenId)
    {
        Revoked.Add(tokenId);
        return Task.FromResult(RevokeResult);
    }

    public Task<CCredentials_GetSteamGuardDetails_Response?> GetSteamGuardDetailsAsync() => Task.FromResult(SteamGuard);

    public Task<CTwoFactor_Status_Response?> GetTwoFactorStatusAsync() => Task.FromResult(TwoFactor);

    public Task<CCredentials_LastCredentialChangeTime_Response?> GetCredentialChangeTimesAsync() =>
        Task.FromResult(CredentialTimes);

    public Task<CPlayer_GetPrivacySettings_Response?> GetPrivacySettingsAsync() => Task.FromResult(Privacy);

    public void SetPersonaName(string name) => Renames.Add(name);

    public Task<long?> GetPointsBalanceAsync() => Task.FromResult(PointsBalance);

    public Task<CLoyaltyRewards_QueryRewardItems_Response?> QueryRewardItemsAsync(
        string? cursor,
        IReadOnlyList<uint> definitionIds)
    {
        ShopReads += definitionIds.Count == 0 ? 1 : 0;

        if (ShopItems is null)
        {
            return Task.FromResult<CLoyaltyRewards_QueryRewardItems_Response?>(null);
        }

        CLoyaltyRewards_QueryRewardItems_Response response = new();
        response.definitions.AddRange(definitionIds.Count == 0
            ? ShopItems
            : ShopItems.Where(item => definitionIds.Contains(item.defid)).Select(Reread));
        return Task.FromResult<CLoyaltyRewards_QueryRewardItems_Response?>(response);
    }

    public Task<EResult> RedeemFreeItemAsync(uint definitionId)
    {
        Redeemed.Add(definitionId);
        return Task.FromResult(RedeemResult);
    }

    public Task<CEcon_GetInventoryItemsWithDescriptions_Response?> GetCommunityInventoryPageAsync(ulong startAssetId)
    {
        InventoryReads++;
        return Task.FromResult(InventoryPages.ElementAtOrDefault(InventoryReads - 1));
    }

    public Task<CFamilyGroups_GetFamilyGroupForUser_Response?> GetFamilyGroupForUserAsync() => Task.FromResult(Membership);

    public Task<CFamilyGroups_GetFamilyGroup_Response?> GetFamilyGroupAsync(ulong familyGroupId) => Task.FromResult(Group);

    public Task<CFamilyGroups_GetSharedLibraryApps_Response?> GetSharedLibraryAppsAsync(ulong familyGroupId) =>
        Task.FromResult(Library);

    public static LoyaltyRewardDefinition ShopItem(uint defid, long cost, string title) => new()
    {
        defid = defid,
        appid = 2_000_000 + defid,
        point_cost = cost,
        active = true,
        community_item_class = (int)ECommunityItemClass.k_ECommunityItemClass_Sticker,
        community_item_data = new LoyaltyRewardDefinition_CommunityItemData { item_title = title, item_image_small = $"{defid}.png" },
    };

    public static CAuthentication_RefreshToken_Enumerate_Response TokensOf(ulong presence, params ulong[] ids)
    {
        CAuthentication_RefreshToken_Enumerate_Response response = new() { requesting_token = presence };
        response.refresh_tokens.AddRange(ids.Select(id => new CAuthentication_RefreshToken_Enumerate_Response.RefreshTokenDescription
        {
            token_id = id,
            token_description = $"Device {id}",
            platform_type = EAuthTokenPlatformType.k_EAuthTokenPlatformType_WebBrowser,
        }));
        return response;
    }

    private LoyaltyRewardDefinition Reread(LoyaltyRewardDefinition item) =>
        CurrentCosts.TryGetValue(item.defid, out long cost) ? ShopItem(item.defid, cost, "reread") : item;
}

/// <summary>Running accounts by name; an account absent from <see cref="Live"/> is stopped.</summary>
internal sealed class FakeLiveAccounts : ILiveAccounts
{
    public Dictionary<string, FakeLiveAccount> Live { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> RunningUsernames => Live.Keys.ToList();

    public ILiveAccount? FindLive(string username) => Live.GetValueOrDefault(username);
}
