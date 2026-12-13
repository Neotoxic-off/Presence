using System.Collections.Concurrent;
using Presence.Steam.Insights;

namespace Presence.Steam.Progress;

/// <summary>What one clearing of the discovery queue did.</summary>
internal sealed record DiscoveryRun(DateTimeOffset At, int Queues, int Skipped, string Message);

/// <summary>The account's opt-in and its last clearing, null before the first one since start.</summary>
internal sealed record DiscoveryState(bool Enabled, DiscoveryRun? LastRun);

internal enum ClearOutcome
{
    Cleared,
    AlreadyClearing,
    SteamDidNotAnswer,
}

/// <summary>
/// Clears the store's discovery queue, which sale events have rewarded with a
/// card per queue. Off by default: an account opts in for a daily run, or asks
/// for one. Each run is bounded (<see cref="MaxQueues"/> queues of at most
/// <see cref="MaxItemsPerQueue"/> games, <see cref="ItemDelay"/> apart).
/// </summary>
internal sealed class DiscoveryQueue(AccountIdStore optIns, TimeProvider clock)
{
    public const int MaxQueues = 3;
    public const int MaxItemsPerQueue = 15;
    public static readonly TimeSpan ItemDelay = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan AutoInterval = TimeSpan.FromHours(24);

    private const ulong Enabled = 1;

    private readonly ConcurrentDictionary<string, DiscoveryRun> _runs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _clearing = new(StringComparer.OrdinalIgnoreCase);

    public DiscoveryState StateOf(string username) => new(IsEnabled(username), _runs.GetValueOrDefault(username));

    public Task SetEnabledAsync(string username, bool enabled) => optIns.SetAsync(username, enabled ? [Enabled] : []);

    /// <summary>Opted in, and not cleared within <see cref="AutoInterval"/>.</summary>
    public bool IsDue(string username) =>
        IsEnabled(username)
        && (!_runs.TryGetValue(username, out DiscoveryRun? last) || clock.GetUtcNow() - last.At >= AutoInterval);

    public async Task<(ClearOutcome Outcome, DiscoveryRun? Run)> ClearAsync(
        IProgressAccount account,
        CancellationToken cancellationToken)
    {
        string username = account.Live.Username;

        if (!_clearing.TryAdd(username, true))
        {
            return (ClearOutcome.AlreadyClearing, null);
        }

        try
        {
            if (await RunAsync(account, cancellationToken).ConfigureAwait(false) is not { } run)
            {
                // Recorded too, so the daily run waits a day instead of retrying on every tick.
                _runs[username] = new DiscoveryRun(clock.GetUtcNow(), 0, 0, "Discovery queue: Steam did not answer");
                return (ClearOutcome.SteamDidNotAnswer, null);
            }

            _runs[username] = run;
            account.Live.AddEvent("info", run.Message);
            return (ClearOutcome.Cleared, run);
        }
        finally
        {
            _clearing.TryRemove(username, out _);
        }
    }

    private bool IsEnabled(string username) => optIns.Get(username)?.Contains(Enabled) == true;

    /// <summary>The run, or null when Steam did not hand out a single queue.</summary>
    private async Task<DiscoveryRun?> RunAsync(IProgressAccount account, CancellationToken cancellationToken)
    {
        int queues = 0;
        int skipped = 0;
        string? stop = null;

        while (queues < MaxQueues && stop is null)
        {
            if (await account.GetDiscoveryQueueAsync().ConfigureAwait(false) is not { } queue)
            {
                if (queues == 0)
                {
                    return null;
                }

                stop = "Steam stopped answering";
                break;
            }

            if (queue.exhausted || queue.appids.Count == 0)
            {
                stop = "Steam has no more queue today";
                break;
            }

            foreach (uint appId in queue.appids.Take(MaxItemsPerQueue))
            {
                if (!await account.SkipDiscoveryQueueItemAsync(appId).ConfigureAwait(false))
                {
                    stop = "Steam refused a skip";
                    break;
                }

                skipped++;
                await Task.Delay(ItemDelay, clock, cancellationToken).ConfigureAwait(false);
            }

            queues += stop is null ? 1 : 0;
        }

        return new DiscoveryRun(clock.GetUtcNow(), queues, skipped, MessageOf(queues, skipped, stop));
    }

    private static string MessageOf(int queues, int skipped, string? stop)
    {
        string done = $"Discovery queue: {queues} queue(s) cleared, {skipped} game(s) seen";
        return stop is null ? done : $"{done} — {stop}";
    }
}
