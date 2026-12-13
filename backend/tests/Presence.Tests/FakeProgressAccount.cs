using Presence.Steam;
using Presence.Steam.Insights;
using Presence.Steam.Progress;
using SteamKit2.Internal;

namespace Presence.Tests;

/// <summary>A logged-on account's progress calls, answered as each test sets, recording what was asked.</summary>
internal sealed class FakeProgressAccount(FakeLiveAccount live) : IProgressAccount
{
    public FakeProgressAccount()
        : this(new FakeLiveAccount())
    {
    }

    public FakeLiveAccount FakeLive => live;

    public ILiveAccount Live => live;

    public BadgeSnapshot? FarmerBadges { get; set; }

    public IReadOnlyList<FamilyPlay>? FamilyRunningApps { get; set; }

    /// <summary>Badges pages by number; a missing page is one that could not be opened.</summary>
    public Dictionary<int, string> BadgePages { get; } = [];

    public List<int> BadgePageReads { get; } = [];

    /// <summary>The player level; null = Steam silent on every badge-level call.</summary>
    public uint? PlayerLevel { get; set; } = 12;

    /// <summary>Badges Steam lists per app as (level, border colour).</summary>
    public Dictionary<uint, (int Level, uint Border)[]> GameBadges { get; } = [];

    public List<uint> BadgeLevelReads { get; } = [];

    public CPlayer_GetCommunityBadgeProgress_Response? CommunityBadge { get; set; }

    public CFamilyGroups_GetChangeLog_Response? ChangeLog { get; set; }

    /// <summary>Discovery queues handed out in order; past the last one Steam is silent.</summary>
    public Queue<CStore_GetDiscoveryQueue_Response> DiscoveryQueues { get; } = new();

    public List<uint> Skipped { get; } = [];

    public HashSet<uint> RefusedSkips { get; } = [];

    public CPrivacySettings? Privacy { get; set; }

    public Dictionary<uint, uint> Players { get; } = [];

    public List<uint> PlayerReads { get; } = [];

    public IReadOnlySet<uint> HeldFamilyApps { get; private set; } = new HashSet<uint>();

    public List<IReadOnlySet<uint>> Holds { get; } = [];

    public Task<string?> ReadBadgePageAsync(int page, CancellationToken cancellationToken)
    {
        BadgePageReads.Add(page);
        return Task.FromResult(BadgePages.GetValueOrDefault(page));
    }

    public Task<CPlayer_GetGameBadgeLevels_Response?> GetGameBadgeLevelsAsync(uint appId)
    {
        BadgeLevelReads.Add(appId);

        if (PlayerLevel is not { } level)
        {
            return Task.FromResult<CPlayer_GetGameBadgeLevels_Response?>(null);
        }

        CPlayer_GetGameBadgeLevels_Response response = new() { player_level = level };
        response.badges.AddRange(GameBadges.GetValueOrDefault(appId, []).Select(badge =>
            new CPlayer_GetGameBadgeLevels_Response.Badge { level = badge.Level, border_color = badge.Border }));
        return Task.FromResult<CPlayer_GetGameBadgeLevels_Response?>(response);
    }

    public Task<CPlayer_GetCommunityBadgeProgress_Response?> GetCommunityBadgeProgressAsync(int badgeId) =>
        Task.FromResult(CommunityBadge);

    public Task<CFamilyGroups_GetChangeLog_Response?> GetFamilyChangeLogAsync(ulong familyGroupId) =>
        Task.FromResult(ChangeLog);

    /// <summary>Set to hold every queue read until it completes.</summary>
    public TaskCompletionSource? DiscoveryGate { get; set; }

    /// <summary>Completes on the first queue read.</summary>
    public TaskCompletionSource DiscoveryAsked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<CStore_GetDiscoveryQueue_Response?> GetDiscoveryQueueAsync()
    {
        DiscoveryAsked.TrySetResult();

        if (DiscoveryGate is { } gate)
        {
            await gate.Task.ConfigureAwait(false);
        }

        return DiscoveryQueues.TryDequeue(out CStore_GetDiscoveryQueue_Response? queue) ? queue : null;
    }

    public Task<bool> SkipDiscoveryQueueItemAsync(uint appId)
    {
        Skipped.Add(appId);
        return Task.FromResult(!RefusedSkips.Contains(appId));
    }

    public Task<CPrivacySettings?> GetPrivacySettingsAsync() => Task.FromResult(Privacy);

    public Task<uint?> GetCurrentPlayersAsync(uint appId)
    {
        PlayerReads.Add(appId);
        return Task.FromResult(Players.TryGetValue(appId, out uint players) ? players : (uint?)null);
    }

    public void HoldFamilyApps(IReadOnlySet<uint> appIds)
    {
        HeldFamilyApps = appIds;
        Holds.Add(appIds);
    }

    public static CStore_GetDiscoveryQueue_Response Queue(params uint[] appIds)
    {
        CStore_GetDiscoveryQueue_Response queue = new();
        queue.appids.AddRange(appIds);
        return queue;
    }
}

/// <summary>Running accounts by name; an account absent from <see cref="Live"/> is stopped.</summary>
internal sealed class FakeProgressAccounts : IProgressAccounts
{
    public Dictionary<string, FakeProgressAccount> Live { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> RunningUsernames => Live.Keys.ToList();

    public IProgressAccount? FindProgress(string username) => Live.GetValueOrDefault(username);
}
