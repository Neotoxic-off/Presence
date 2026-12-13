using Serilog;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>A DLC the store gives away right now for a game the account owns.</summary>
internal sealed record FreeDlc(uint AppId, string Name, uint BaseAppId, uint? PackageId);

/// <summary>Where the free DLC of one account stand.</summary>
/// <param name="Pending">Free DLC found and not requested yet.</param>
/// <param name="BudgetLeft">License requests the account may still send this hour.</param>
/// <param name="ResumesAt">ISO date the next request frees up; null while some are left.</param>
/// <param name="ScannedAt">ISO date of the last DLC lookup; null before the first.</param>
internal sealed record FreeDlcStatus(int Pending, int BudgetLeft, int BudgetPerHour, string? ResumesAt, string? ScannedAt);

/// <summary>Which DLC of the owned games are free and not owned yet.</summary>
internal static class FreeDlcSelection
{
    private const uint FullDiscount = 100;

    /// <summary>Released DLC of the owned games that cost nothing now, minus the owned and the excluded ones.</summary>
    public static IReadOnlyList<uint> Candidates(
        IEnumerable<CStoreBrowse_GetDLCForApps_Response.DLCData> dlc,
        IReadOnlySet<uint> owned,
        IReadOnlySet<uint> excluded) =>
        [.. dlc
            .Where(item => item.appid > 0 && !item.coming_soon && (item.free || item.discount == FullDiscount))
            .Select(item => item.appid)
            .Where(appId => !owned.Contains(appId) && !excluded.Contains(appId))
            .Distinct()];

    /// <summary>The candidates whose store item confirms a free DLC.</summary>
    public static IReadOnlyList<FreeDlc> Confirm(IEnumerable<StoreItem> items, DateTimeOffset now) =>
        [.. StoreFreeFeed.Select(items, now)
            .Where(game => game.BaseAppId is > 0)
            .Select(game => new FreeDlc(game.AppId, game.Name, game.BaseAppId ?? 0, game.PackageId))];
}

/// <summary>
/// Claims the free DLC of the games each account owns, through the verified
/// claim path (library check, notifications only for real results). A lookup
/// reads the owned games, their DLC (<c>StoreBrowse.GetDLCForApps</c>) and the
/// free ones' store items (<c>StoreBrowse.GetItems</c>); the DLC found are then
/// requested within the account's <see cref="LicenseBudget"/>, the rest at the
/// next pass. With auto-claim on, running accounts get a pass every hour.
/// </summary>
internal sealed class FreeDlcClaimer(
    IFreeLicenseClaimer claimer,
    IStoreSessions stores,
    StoreLedger ledger,
    LicenseBudget budget,
    TimeProvider clock,
    ILogger logger)
{
    public const int OwnedPerCall = 200;
    public const int MaxDlcCalls = 10;
    public const int ItemsPerCall = 50;
    public const int MaxItemCalls = 10;

    /// <summary>License requests a DLC pass never takes: a limited-time free game can always go out.</summary>
    public const int ReservedForFreeGames = 10;

    public static readonly TimeSpan RescanAfter = TimeSpan.FromHours(12);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private sealed record Plan(DateTimeOffset ScannedAt, IReadOnlyList<FreeDlc> Pending);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Plan> _plans = new(StringComparer.OrdinalIgnoreCase);

    // shortcut: in memory, so after a restart each refused DLC is asked for once more; persist it if that costs too much.
    private readonly Dictionary<string, HashSet<uint>> _refused = new(StringComparer.OrdinalIgnoreCase);

    public FreeDlcStatus Status(string username)
    {
        Plan? plan = PlanOf(username);
        return new FreeDlcStatus(
            plan?.Pending.Count ?? 0,
            budget.Remaining(username),
            LicenseBudget.PerHour,
            budget.ResumesAt(username)?.ToString("O"),
            plan?.ScannedAt.ToString("O"));
    }

    /// <summary>One pass on the account: running, or in a claim-only session when it is stopped.</summary>
    public Task<FreeLicenseResult> ClaimAsync(string username, CancellationToken cancellationToken) =>
        claimer.WithClaimSessionAsync(username, () => ClaimInSessionAsync(username), cancellationToken);

    /// <summary>Every hour while <paramref name="enabled"/> says so, a pass on each running account with budget left.</summary>
    public async Task RunAsync(Func<bool> enabled, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Waits first: at startup the accounts are still logging on.
                await Task.Delay(Interval, clock, cancellationToken).ConfigureAwait(false);

                if (enabled())
                {
                    await ClaimRunningAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    public async Task ClaimRunningAsync(CancellationToken cancellationToken)
    {
        foreach (string username in claimer.RunningUsernames.Where(username => budget.Remaining(username) > ReservedForFreeGames))
        {
            FreeLicenseResult result = await ClaimAsync(username, cancellationToken).ConfigureAwait(false);
            logger.Information("Free DLC on {Username}: {Message}", username, result.Message);
        }
    }

    private async Task<FreeLicenseResult> ClaimInSessionAsync(string username)
    {
        if (stores.FindStore(username) is not { } store)
        {
            return new FreeLicenseResult(false, [], "Account is not logged on");
        }

        if (await store.GetCountryAsync().ConfigureAwait(false) is { } country)
        {
            ledger.SetCountry(username, country);
        }

        if (await PendingAsync(username, store).ConfigureAwait(false) is not { } pending)
        {
            return new FreeLicenseResult(false, [], "Steam did not answer the DLC lookup — try again later");
        }

        if (pending.Count == 0)
        {
            return new FreeLicenseResult(true, [], "No free DLC left for this account's games");
        }

        int allowed = budget.Take(username, pending.Count, ReservedForFreeGames);

        if (allowed == 0)
        {
            return new FreeLicenseResult(
                false,
                [],
                $"{pending.Count} free DLC wait: the DLC share of this hour's {LicenseBudget.PerHour} license requests is used, the rest goes next hour");
        }

        FreeDlc[] batch = [.. pending.Take(allowed)];
        FreeLicenseResult result = await claimer
            .RequestFreeLicensesAsync(username, [.. batch.Select(dlc => dlc.AppId)], Packages(batch))
            .ConfigureAwait(false);

        Settle(username, batch, result);
        int left = pending.Count - batch.Length;

        return left > 0
            ? result with { Message = $"{result.Message}; {left} more free DLC go out with next hour's budget" }
            : result;
    }

    /// <summary>
    /// The batch leaves the plan, except DLC that failed for now (rate limit,
    /// timeout, library slow to show it): those go out again at the next pass.
    /// DLC Steam refused for good are not asked for again; granted ones get their names in the ledger.
    /// </summary>
    private void Settle(string username, FreeDlc[] batch, FreeLicenseResult result)
    {
        Dictionary<uint, string> names = batch.ToDictionary(dlc => dlc.AppId, dlc => dlc.Name);
        ledger.RecordClaimed(username, result.Granted, names.GetValueOrDefault);
        ILookup<bool, uint> failures = (result.Reasons ?? new Dictionary<uint, string>())
            .ToLookup(failure => FreeLicenseOutcome.IsRefusal(failure.Value), failure => failure.Key);
        HashSet<uint> retried = [.. failures[false]];

        lock (_gate)
        {
            if (_plans.TryGetValue(username, out Plan? plan))
            {
                _plans[username] = plan with
                {
                    Pending = [.. plan.Pending.Where(dlc => !names.ContainsKey(dlc.AppId) || retried.Contains(dlc.AppId))],
                };
            }

            RefusedLocked(username).UnionWith(failures[true]);
        }
    }

    /// <summary>The plan's pending DLC, after a new lookup when it is empty and old enough; null when Steam did not answer.</summary>
    private async Task<IReadOnlyList<FreeDlc>?> PendingAsync(string username, IStoreSession store)
    {
        if (PlanOf(username) is { } plan && (plan.Pending.Count > 0 || clock.GetUtcNow() - plan.ScannedAt < RescanAfter))
        {
            return plan.Pending;
        }

        // A DLC the owner removed is never claimed again.
        HashSet<uint> excluded = [.. ledger.Get(username).Removed];

        lock (_gate)
        {
            excluded.UnionWith(RefusedLocked(username));
        }

        if (await LookUpAsync(username, store, excluded).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        lock (_gate)
        {
            _plans[username] = new Plan(clock.GetUtcNow(), found);
        }

        logger.Information("{Count} free DLC found for {Username}'s games", found.Count, username);
        return found;
    }

    private async Task<IReadOnlyList<FreeDlc>?> LookUpAsync(string username, IStoreSession store, IReadOnlySet<uint> excluded)
    {
        if (await store.OwnedAppsAsync().ConfigureAwait(false) is not { } owned)
        {
            return null;
        }

        List<CStoreBrowse_GetDLCForApps_Response.DLCData> dlc = [];

        // shortcut: only the first MaxDlcCalls × OwnedPerCall owned games are looked at; page across passes if a library is bigger.
        foreach (uint[] games in owned.Order().Chunk(OwnedPerCall).Take(MaxDlcCalls))
        {
            if (await store.GetDlcForAppsAsync(games).ConfigureAwait(false) is not { } batch)
            {
                return null;
            }

            dlc.AddRange(batch);
        }

        List<StoreItem> items = [];

        foreach (uint[] candidates in FreeDlcSelection.Candidates(dlc, owned, excluded).Chunk(ItemsPerCall).Take(MaxItemCalls))
        {
            if (await store.GetItemsAsync(candidates).ConfigureAwait(false) is not { } batch)
            {
                return null;
            }

            items.AddRange(batch);
        }

        return await NotOwnedAsync(username, FreeDlcSelection.Confirm(items, clock.GetUtcNow())).ConfigureAwait(false);
    }

    /// <summary>The owned-games list leaves DLC out: one already owned through its package is only seen here.</summary>
    private async Task<IReadOnlyList<FreeDlc>> NotOwnedAsync(string username, IReadOnlyList<FreeDlc> free)
    {
        if (free.Count == 0)
        {
            return free;
        }

        IReadOnlyDictionary<string, IReadOnlyList<uint>> owned = await claimer
            .OwnedAppsAsync([.. free.Select(dlc => dlc.AppId)], Packages(free))
            .ConfigureAwait(false);
        IReadOnlyList<uint> ownedDlc = owned.GetValueOrDefault(username) ?? [];

        return [.. free.Where(dlc => !ownedDlc.Contains(dlc.AppId))];
    }

    private static Dictionary<uint, uint> Packages(IEnumerable<FreeDlc> batch) =>
        batch.Where(dlc => dlc.PackageId is > 0).ToDictionary(dlc => dlc.AppId, dlc => dlc.PackageId ?? 0);

    private Plan? PlanOf(string username)
    {
        lock (_gate)
        {
            return _plans.GetValueOrDefault(username);
        }
    }

    /// <summary>Call under <see cref="_gate"/>.</summary>
    private HashSet<uint> RefusedLocked(string username)
    {
        if (!_refused.TryGetValue(username, out HashSet<uint>? refused))
        {
            refused = [];
            _refused[username] = refused;
        }

        return refused;
    }
}
