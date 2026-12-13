using System.Diagnostics.CodeAnalysis;
using Serilog;
using SteamKit2;
using SteamKit2.Internal;
using SteamKit2.WebUI.Internal;
using AuthenticationService = SteamKit2.Internal.Authentication;
using StoreBrowseService = SteamKit2.Internal.StoreBrowse;
using UserAccountService = SteamKit2.Internal.UserAccount;

namespace Presence.Steam.Insights;

/// <summary>
/// <see cref="ILiveAccount"/> over the worker's SteamKit2 session: each call
/// forwards one unified message and keeps the body only when Steam answers OK.
/// </summary>
[ExcludeFromCodeCoverage(Justification =
    "Forwards to SteamKit2 unified messages over a live Steam CM session, which tests cannot open; "
    + "the mapping of every answer lives in AccountSecurity, PointsShop, InventoryValuation and FamilySharing, which are tested.")]
internal sealed class LiveSteamAccount : ILiveAccount
{
    private const uint CommunityAppId = 753;
    private const ulong CommunityContextId = 6;
    private const int InventoryPageSize = 2000;
    private const int RewardPageSize = 1000;

    private readonly SteamPresenceWorker _worker;
    private readonly SteamFriends _friends;
    private readonly ILogger _logger;
    private readonly AuthenticationService _authentication;
    private readonly Credentials _credentials;
    private readonly TwoFactor _twoFactor;
    private readonly Parental _parental;
    private readonly LoyaltyRewards _loyaltyRewards;
    private readonly Econ _econ;
    private readonly FamilyGroups _familyGroups;
    private readonly StoreBrowseService _storeBrowse;
    private readonly UserAccountService _userAccount;
    private readonly Player _player;

    /// <summary>The account's store country, read once: prices are only right in it.</summary>
    private string? _country;

    public LiveSteamAccount(SteamClient client, SteamPresenceWorker worker, ILogger logger)
    {
        SteamUnifiedMessages unified = client.GetHandler<SteamUnifiedMessages>()
            ?? throw new InvalidOperationException("SteamKit2 client has no unified-messages handler");
        _friends = client.GetHandler<SteamFriends>()
            ?? throw new InvalidOperationException("SteamKit2 client has no friends handler");
        _worker = worker;
        _logger = logger;
        _authentication = unified.CreateService<AuthenticationService>();
        _credentials = unified.CreateService<Credentials>();
        _twoFactor = unified.CreateService<TwoFactor>();
        _parental = unified.CreateService<Parental>();
        _loyaltyRewards = unified.CreateService<LoyaltyRewards>();
        _econ = unified.CreateService<Econ>();
        _familyGroups = unified.CreateService<FamilyGroups>();
        _storeBrowse = unified.CreateService<StoreBrowseService>();
        _userAccount = unified.CreateService<UserAccountService>();
        _player = unified.CreateService<Player>();
    }

    public string Username => _worker.Username;

    public ulong SteamId => _worker.SteamId64 ?? 0;

    public IReadOnlyList<uint> IdledAppIds => _worker.IdledAppIds;

    public string? WalletCurrency => _worker.Health.WalletCurrency;

    public string NameOf(uint appId) => _worker.NameOf(appId);

    public string? PersonaNameOf(ulong steamId) =>
        steamId == SteamId
            ? _worker.PersonaName
            : _friends.GetFriendPersonaName(new SteamID(steamId)) is { Length: > 0 } name ? name : null;

    public void AddEvent(string level, string message) => _worker.AddEvent(level, message);

    public void Notify(
        string title,
        string description,
        uint color,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null) =>
        _worker.Notify(title, description, color, fields, titleUrl);

    public Task<CAuthentication_RefreshToken_Enumerate_Response?> EnumerateTokensAsync() =>
        BodyAsync(_authentication.EnumerateTokens(new CAuthentication_RefreshToken_Enumerate_Request()));

    public async Task<EResult> RevokeTokenAsync(ulong tokenId) =>
        await ResultAsync(_authentication.RevokeRefreshToken(new CAuthentication_RefreshToken_Revoke_Request
        {
            token_id = tokenId,
            steamid = SteamId,
            revoke_action = EAuthTokenRevokeAction.k_EAuthTokenRevokePermanent,
        })).ConfigureAwait(false);

    public Task<CCredentials_GetSteamGuardDetails_Response?> GetSteamGuardDetailsAsync() =>
        BodyAsync(_credentials.GetSteamGuardDetails(new CCredentials_GetSteamGuardDetails_Request()));

    public Task<CTwoFactor_Status_Response?> GetTwoFactorStatusAsync() =>
        BodyAsync(_twoFactor.QueryStatus(new CTwoFactor_Status_Request { steamid = SteamId }));

    public Task<CCredentials_LastCredentialChangeTime_Response?> GetCredentialChangeTimesAsync() =>
        BodyAsync(_credentials.GetCredentialChangeTimeDetails(new CCredentials_LastCredentialChangeTime_Request()));

    public Task<CPlayer_GetPrivacySettings_Response?> GetPrivacySettingsAsync() =>
        BodyAsync(_player.GetPrivacySettings(new CPlayer_GetPrivacySettings_Request()));

    /// <summary>
    /// SteamKit2 sends the new name with the persona state already set, so the
    /// online status and the game shown to friends stay as they are.
    /// </summary>
    public void SetPersonaName(string name) => _friends.SetPersonaName(name);

    /// <summary>The account's Steam level, which Steam returns with the badge levels of any app.</summary>
    public async Task<uint?> GetSteamLevelAsync() =>
        (await BodyAsync(_player.GetGameBadgeLevels(new CPlayer_GetGameBadgeLevels_Request { appid = CommunityAppId }))
            .ConfigureAwait(false))?.player_level;

    public Task<CParental_GetParentalSettings_Response?> GetParentalSettingsAsync() =>
        BodyAsync(_parental.GetParentalSettings(new CParental_GetParentalSettings_Request { steamid = SteamId }));

    public async Task<long?> GetPointsBalanceAsync() =>
        (await BodyAsync(_loyaltyRewards.GetSummary(new CLoyaltyRewards_GetSummary_Request { steamid = SteamId }))
            .ConfigureAwait(false))?.summary?.points;

    public Task<CLoyaltyRewards_QueryRewardItems_Response?> QueryRewardItemsAsync(
        string? cursor,
        IReadOnlyList<uint> definitionIds)
    {
        CLoyaltyRewards_QueryRewardItems_Request request = new()
        {
            language = "english",
            cursor = cursor ?? string.Empty,
            count = RewardPageSize,
        };
        request.definitionids.AddRange(definitionIds);
        return BodyAsync(_loyaltyRewards.QueryRewardItems(request));
    }

    public async Task<EResult> RedeemFreeItemAsync(uint definitionId) =>
        await ResultAsync(_loyaltyRewards.RedeemPoints(new CLoyaltyRewards_RedeemPoints_Request
        {
            defid = definitionId,
            expected_points_cost = 0,
        })).ConfigureAwait(false);

    public Task<CEcon_GetInventoryItemsWithDescriptions_Response?> GetCommunityInventoryPageAsync(ulong startAssetId) =>
        BodyAsync(_econ.GetInventoryItemsWithDescriptions(new CEcon_GetInventoryItemsWithDescriptions_Request
        {
            steamid = SteamId,
            appid = CommunityAppId,
            contextid = CommunityContextId,
            get_descriptions = true,
            language = "english",
            start_assetid = startAssetId,
            count = InventoryPageSize,
        }));

    public Task<CFamilyGroups_GetFamilyGroupForUser_Response?> GetFamilyGroupForUserAsync() =>
        BodyAsync(_familyGroups.GetFamilyGroupForUser(new CFamilyGroups_GetFamilyGroupForUser_Request
        {
            steamid = SteamId,
            include_family_group_response = true,
        }));

    public Task<CFamilyGroups_GetFamilyGroup_Response?> GetFamilyGroupAsync(ulong familyGroupId) =>
        BodyAsync(_familyGroups.GetFamilyGroup(new CFamilyGroups_GetFamilyGroup_Request { family_groupid = familyGroupId }));

    public Task<CFamilyGroups_GetSharedLibraryApps_Response?> GetSharedLibraryAppsAsync(ulong familyGroupId) =>
        BodyAsync(_familyGroups.GetSharedLibraryApps(new CFamilyGroups_GetSharedLibraryApps_Request
        {
            family_groupid = familyGroupId,
            steamid = SteamId,
            include_own = true,
            include_non_games = true,
        }));

    public async Task<SteamKit2.Internal.CStoreBrowse_GetItems_Response?> GetStoreItemsAsync(IReadOnlyList<uint> appIds)
    {
        _country ??= (await BodyAsync(_userAccount.GetUserCountry(
            new SteamKit2.Internal.CUserAccount_GetUserCountry_Request { steamid = SteamId })).ConfigureAwait(false))?.country;

        if (string.IsNullOrEmpty(_country))
        {
            return null; // another region's prices would be wrong for this account
        }

        SteamKit2.Internal.CStoreBrowse_GetItems_Request request = new()
        {
            context = new SteamKit2.Internal.StoreBrowseContext { language = "english", country_code = _country },
            data_request = new SteamKit2.Internal.StoreBrowseItemDataRequest { include_all_purchase_options = true },
        };
        request.ids.AddRange(appIds.Select(appId => new SteamKit2.Internal.StoreItemID { appid = appId }));
        return await BodyAsync(_storeBrowse.GetItems(request)).ConfigureAwait(false);
    }

    public Task<CPlayer_GetOwnedGames_Response?> GetOwnedGamesAsync() =>
        BodyAsync(_player.GetOwnedGames(new CPlayer_GetOwnedGames_Request
        {
            steamid = SteamId,
            include_appinfo = true,
            include_played_free_games = true,
        }));

    private async Task<T?> BodyAsync<T>(AsyncJob<SteamUnifiedMessages.ServiceMethodResponse<T>> job)
        where T : ProtoBuf.IExtensible, new()
    {
        try
        {
            SteamUnifiedMessages.ServiceMethodResponse<T> response = await job;
            return response.Result == EResult.OK ? response.Body : default;
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Debug(exception, "Steam did not answer {Message}", typeof(T).Name);
            return default;
        }
    }

    private async Task<EResult> ResultAsync<T>(AsyncJob<SteamUnifiedMessages.ServiceMethodResponse<T>> job)
        where T : ProtoBuf.IExtensible, new()
    {
        try
        {
            return (await job).Result;
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Debug(exception, "Steam did not answer {Message}", typeof(T).Name);
            return EResult.Timeout;
        }
    }
}
