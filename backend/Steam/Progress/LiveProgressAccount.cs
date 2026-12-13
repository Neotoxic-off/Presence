using System.Diagnostics.CodeAnalysis;
using Presence.Steam.Insights;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam.Progress;

/// <summary>
/// <see cref="IProgressAccount"/> over the worker's SteamKit2 session: each call
/// forwards one Steam message and keeps the answer only when Steam says OK.
/// </summary>
[ExcludeFromCodeCoverage(Justification =
    "Forwards to SteamKit2 over a live Steam CM session, which tests cannot open; "
    + "every answer is mapped in ProgressReader, FamilyHolds, FamilyChangeLog, LevelUps, DiscoveryQueue, PrivacyAudit and PlayerCounts, which are tested.")]
internal sealed class LiveProgressAccount : IProgressAccount
{
    private const EStoreDiscoveryQueueType QueueType = EStoreDiscoveryQueueType.k_EStoreDiscoveryQueueTypeNew;

    private readonly SteamPresenceWorker _worker;
    private readonly ILogger _logger;
    private readonly Player _player;
    private readonly FamilyGroups _familyGroups;
    private readonly Store _store;
    private readonly SteamUserStats _userStats;
    private volatile IReadOnlyList<FamilyPlay>? _familyRunningApps;

    public LiveProgressAccount(SteamClient client, CallbackManager callbacks, SteamPresenceWorker worker, ILiveAccount live, ILogger logger)
    {
        SteamUnifiedMessages unified = client.GetHandler<SteamUnifiedMessages>()
            ?? throw new InvalidOperationException("SteamKit2 client has no unified-messages handler");
        _userStats = client.GetHandler<SteamUserStats>()
            ?? throw new InvalidOperationException("SteamKit2 client has no user-stats handler");
        _worker = worker;
        _logger = logger;
        Live = live;
        _player = unified.CreateService<Player>();
        _familyGroups = unified.CreateService<FamilyGroups>();
        _store = unified.CreateService<Store>();
        // Registering the client service is what routes Steam's pushes to the callback below.
        unified.CreateService<FamilyGroupsClient>();
        callbacks.Subscribe<SteamUnifiedMessages.ServiceMethodNotification<CFamilyGroupsClient_NotifyRunningApps_Notification>>(
            OnFamilyRunningApps);
    }

    public ILiveAccount Live { get; }

    public BadgeSnapshot? FarmerBadges => _worker.FarmerBadges;

    public IReadOnlyList<FamilyPlay>? FamilyRunningApps => _familyRunningApps;

    public async Task<string?> ReadBadgePageAsync(int page, CancellationToken cancellationToken)
    {
        try
        {
            return await ((ICardFarmSession)_worker).ReadBadgePageAsync(page, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            _logger.Warning("Badges page unreachable: {Error}", exception.Message);
            return null;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.Warning("Badges page timed out");
            return null;
        }
    }

    public Task<CPlayer_GetGameBadgeLevels_Response?> GetGameBadgeLevelsAsync(uint appId) =>
        BodyAsync(_player.GetGameBadgeLevels(new CPlayer_GetGameBadgeLevels_Request { appid = appId }));

    public Task<CPlayer_GetCommunityBadgeProgress_Response?> GetCommunityBadgeProgressAsync(int badgeId) =>
        BodyAsync(_player.GetCommunityBadgeProgress(new CPlayer_GetCommunityBadgeProgress_Request
        {
            steamid = Live.SteamId,
            badgeid = badgeId,
        }));

    public Task<CFamilyGroups_GetChangeLog_Response?> GetFamilyChangeLogAsync(ulong familyGroupId) =>
        BodyAsync(_familyGroups.GetChangeLog(new CFamilyGroups_GetChangeLog_Request { family_groupid = familyGroupId }));

    public Task<CStore_GetDiscoveryQueue_Response?> GetDiscoveryQueueAsync() =>
        BodyAsync(_store.GetDiscoveryQueue(new CStore_GetDiscoveryQueue_Request
        {
            queue_type = QueueType,
            rebuild_queue = true,
        }));

    public async Task<bool> SkipDiscoveryQueueItemAsync(uint appId) =>
        await BodyAsync(_store.SkipDiscoveryQueueItem(new CStore_SkipDiscoveryQueueItem_Request
        {
            queue_type = QueueType,
            appid = appId,
        })).ConfigureAwait(false) is not null;

    public async Task<CPrivacySettings?> GetPrivacySettingsAsync() =>
        (await BodyAsync(_player.GetPrivacySettings(new CPlayer_GetPrivacySettings_Request())).ConfigureAwait(false))
            ?.privacy_settings;

    public async Task<uint?> GetCurrentPlayersAsync(uint appId)
    {
        try
        {
            SteamUserStats.NumberOfPlayersCallback answer = await _userStats.GetNumberOfCurrentPlayers(appId);
            return answer.Result == EResult.OK ? answer.NumPlayers : null;
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Debug(exception, "Steam did not answer the player count of {AppId}", appId);
            return null;
        }
    }

    public IReadOnlySet<uint> HeldFamilyApps => _worker.HeldFamilyApps;

    public void HoldFamilyApps(IReadOnlySet<uint> appIds) => _worker.HoldFamilyApps(appIds);

    private void OnFamilyRunningApps(
        SteamUnifiedMessages.ServiceMethodNotification<CFamilyGroupsClient_NotifyRunningApps_Notification> notification) =>
        _familyRunningApps = notification.Body.running_apps
            .SelectMany(app => app.playing_members.Select(member => new FamilyPlay(app.appid, member.member_steamid)))
            .ToList();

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
}
