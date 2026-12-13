using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Presence.Steam.Progress;

/// <summary>The checks the progress watcher runs on each logged-on account.</summary>
internal sealed record ProgressChecks(FamilyHolds Holds, FamilyChangeLog ChangeLog, LevelUps LevelUps, DiscoveryQueue Discovery);

/// <summary>
/// Background pass over every logged-on account: family holds on each tick
/// (they only read the last family push, so they are cheap), the family change
/// log every 30 minutes, the level every 6 hours, and the opted-in discovery
/// queue once a day.
/// </summary>
internal sealed class ProgressWatcher(IProgressAccounts accounts, ProgressChecks checks, TimeProvider clock)
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ChangeLogInterval = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan LevelInterval = TimeSpan.FromHours(6);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastChangeLog = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastLevel = new(StringComparer.OrdinalIgnoreCase);

    public async Task TickAsync(CancellationToken cancellationToken)
    {
        foreach (string username in accounts.RunningUsernames)
        {
            if (accounts.FindProgress(username) is not { } account)
            {
                continue;
            }

            await checks.Holds.CheckAsync(account).ConfigureAwait(false);

            if (IsDue(_lastChangeLog, username, ChangeLogInterval))
            {
                await checks.ChangeLog.CheckAsync(account).ConfigureAwait(false);
            }

            if (IsDue(_lastLevel, username, LevelInterval))
            {
                await checks.LevelUps.CheckAsync(account).ConfigureAwait(false);
            }

            if (checks.Discovery.IsDue(username))
            {
                await checks.Discovery.ClearAsync(account, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Timer loop; every decision is in TickAsync, which is tested.")]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TickInterval, clock, cancellationToken).ConfigureAwait(false);
                await TickAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>True, and marks the check as run now, when it last ran <paramref name="interval"/> ago or never.</summary>
    private bool IsDue(ConcurrentDictionary<string, DateTimeOffset> lastRun, string username, TimeSpan interval)
    {
        DateTimeOffset now = clock.GetUtcNow();

        if (lastRun.TryGetValue(username, out DateTimeOffset last) && now - last < interval)
        {
            return false;
        }

        lastRun[username] = now;
        return true;
    }
}
