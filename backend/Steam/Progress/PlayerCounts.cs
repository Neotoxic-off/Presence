using System.Collections.Concurrent;

namespace Presence.Steam.Progress;

/// <summary>
/// How many people play a game right now, asked through any running account
/// and shared by all of them for <see cref="CacheTtl"/>. A request reads at
/// most <see cref="MaxBatch"/> games.
/// </summary>
internal sealed class PlayerCounts(IProgressAccounts accounts, TimeProvider clock)
{
    public const int MaxBatch = 24;
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    /// <summary>Null players: Steam did not answer, cached too so a silent game is not asked again at once.</summary>
    private readonly ConcurrentDictionary<uint, (uint? Players, DateTimeOffset ReadAt)> _cache = new();

    public int CachedCount => _cache.Count;

    /// <summary>Counts by app id; a game Steam does not answer for, or with no account running, is left out.</summary>
    public async Task<IReadOnlyDictionary<uint, uint>> GetAsync(IEnumerable<uint> appIds)
    {
        DateTimeOffset now = clock.GetUtcNow();
        Dictionary<uint, uint> counts = [];
        Lazy<IProgressAccount?> source = new(FirstRunning);

        foreach (uint appId in appIds.Distinct().Take(MaxBatch))
        {
            if (!_cache.TryGetValue(appId, out (uint? Players, DateTimeOffset ReadAt) cached) || now - cached.ReadAt >= CacheTtl)
            {
                if (source.Value is not { } account)
                {
                    continue;
                }

                cached = (await account.GetCurrentPlayersAsync(appId).ConfigureAwait(false), now);
                Store(appId, cached, now);
            }

            if (cached.Players is { } players)
            {
                counts[appId] = players;
            }
        }

        return counts;
    }

    private void Store(uint appId, (uint? Players, DateTimeOffset ReadAt) entry, DateTimeOffset now)
    {
        foreach (KeyValuePair<uint, (uint? Players, DateTimeOffset ReadAt)> old in _cache)
        {
            if (now - old.Value.ReadAt >= CacheTtl)
            {
                _cache.TryRemove(old.Key, out _);
            }
        }

        _cache[appId] = entry;
    }

    private IProgressAccount? FirstRunning() =>
        accounts.RunningUsernames.Select(accounts.FindProgress).FirstOrDefault(account => account is not null);
}
