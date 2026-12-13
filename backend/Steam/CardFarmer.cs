using System.Security.Cryptography;
using Presence.Steam.Activity;
using Serilog;

namespace Presence.Steam;

/// <summary>What card farming needs from the Steam session it runs in.</summary>
internal interface ICardFarmSession
{
    /// <summary>The account still wants card farming and the worker still runs; read again under the gate before a swap.</summary>
    bool KeepFarming { get; }

    /// <summary>Logged on and not paused: a badges read makes sense.</summary>
    bool CanReadBadges { get; }

    /// <summary>A custom title takes one of Steam's games-played entries.</summary>
    bool HasCustomTitle { get; }

    /// <summary>One badges page, signed in as the account; null when it could not be opened.</summary>
    Task<string?> ReadBadgePageAsync(int page, CancellationToken cancellationToken);

    /// <summary>Replaces the announced apps; called under the apps gate.</summary>
    void SwapAnnouncedApps(IReadOnlyList<uint> apps);

    /// <summary>The farmed set changed: announce it; <paramref name="started"/> on the first set of a run.</summary>
    void OnFarming(IReadOnlyList<uint> apps, bool started);

    /// <summary>No drop left: hands the announced set back to the configured games.</summary>
    void OnFarmingDone(bool wasFarming);
}

/// <summary>
/// Re-reads the badges every 20-30 min while the toggle is on and announces
/// the games that still drop cards the way ArchiSteamFarm farms them (see
/// <see cref="BadgePage.SelectFarmApps"/>), until no drop is left. One loop at a time.
/// </summary>
/// <summary>What following the farming toggle did.</summary>
internal readonly record struct FarmToggle(bool OwnsAnnouncedSet, bool TurnedOff);

internal sealed class CardFarmer
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BadgePageDelay = TimeSpan.FromSeconds(2);
    private const int JitterMinutes = 10;

    private readonly ICardFarmSession _session;
    private readonly Lock _appsGate;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ILogger _logger;
    private int _loopRunning;
    private volatile IReadOnlyList<uint>? _farmApps;

    /// <param name="appsGate">The worker's lock over its announced apps, shared so a toggle edit and a swap never interleave.</param>
    public CardFarmer(
        ICardFarmSession session,
        Lock appsGate,
        Func<TimeSpan, CancellationToken, Task> delay,
        ILogger logger)
    {
        _session = session;
        _appsGate = appsGate;
        _delay = delay;
        _logger = logger;
    }

    /// <summary>Apps announced for card drops; null = not farming, the configured games and goals decide.</summary>
    public IReadOnlyList<uint>? FarmApps => _farmApps;

    /// <summary>Games still dropping cards at the last badges read; null until read.</summary>
    public IReadOnlyList<CardDropGame>? CardDrops { get; private set; }

    /// <summary>XP and card sets from the same badges read, so the progress view need not read them again.</summary>
    public BadgeSnapshot? Badges { get; private set; }

    /// <summary>The last read found no drop left; cleared when the loop starts again.</summary>
    public bool IsDone { get; private set; }

    private int MaxApps => _session.HasCustomTitle ? BadgePage.MaxFarmedApps - 1 : BadgePage.MaxFarmedApps;

    /// <summary>Runs the loop until no drop is left, the toggle goes off or the run stops; no-op while one runs.</summary>
    public async Task RunAsync(CancellationToken runToken)
    {
        if (Interlocked.Exchange(ref _loopRunning, 1) == 1)
        {
            return;
        }

        IsDone = false;

        try
        {
            await _delay(FirstCheckDelay, runToken).ConfigureAwait(false);

            while (_session.KeepFarming && !runToken.IsCancellationRequested)
            {
                bool? farming = await CheckAsync(runToken).ConfigureAwait(false);

                if (farming == false)
                {
                    return;
                }

                TimeSpan wait = farming == true
                    ? CheckInterval + TimeSpan.FromSeconds(RandomNumberGenerator.GetInt32(JitterMinutes * 60))
                    : RetryDelay;
                await _delay(wait, runToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (runToken.IsCancellationRequested)
        {
            // stopping
        }
        finally
        {
            Interlocked.Exchange(ref _loopRunning, 0);
        }
    }

    /// <summary>Toggle off: the configured games take over again. True when farming owned the announced set.</summary>
    public bool TurnOff()
    {
        bool wasFarming = _farmApps is not null;
        _farmApps = null;
        CardDrops = null;
        return wasFarming;
    }

    /// <summary>
    /// Follows the toggle on an account edit: off hands the announced set back,
    /// on starts the loop unless one runs. The result says whether farming owns
    /// the announced set, so the edit leaves the games alone, and whether this
    /// call ended a farming run.
    /// </summary>
    public FarmToggle Follow(bool enabled, CancellationToken runToken)
    {
        if (!enabled)
        {
            return new FarmToggle(OwnsAnnouncedSet: false, TurnedOff: TurnOff());
        }

        RunAsync(runToken).LogFailure(_logger, "Card farming stopped on an error");
        return new FarmToggle(OwnsAnnouncedSet: _farmApps is not null, TurnedOff: false);
    }

    /// <summary>
    /// A new item reached the inventory while farming: re-reads the badges now
    /// instead of at the next check. The games whose remaining drops went down;
    /// empty when not farming or the read failed.
    /// </summary>
    public async Task<IReadOnlyList<uint>> RefreshAfterNewItemsAsync(CancellationToken runToken)
    {
        if (_farmApps is null || CardDrops is not { } before)
        {
            return [];
        }

        await CheckAsync(runToken).ConfigureAwait(false);
        return CardDropAlerts.Dropped(before, CardDrops);
    }

    /// <summary>A title set mid-run needs a games-played entry: drops the last farmed app when the list is full.</summary>
    public void FitTitle()
    {
        lock (_appsGate)
        {
            if (_farmApps is { } apps && apps.Count > MaxApps)
            {
                _farmApps = apps.Take(MaxApps).ToList();
                _session.SwapAnnouncedApps(_farmApps);
            }
        }
    }

    /// <summary>True while farming, false once nothing is left, null when the badges could not be read.</summary>
    private async Task<bool?> CheckAsync(CancellationToken runToken)
    {
        if (!_session.CanReadBadges)
        {
            return null;
        }

        IReadOnlyList<CardDropGame>? drops = await ReadDropsAsync(runToken).ConfigureAwait(false);

        if (drops is null)
        {
            return null;
        }

        IReadOnlyList<CardDropGame> remaining = drops.Where(game => game.DropsRemaining > 0).ToList();
        IReadOnlyList<uint> apps = BadgePage.SelectFarmApps(drops, MaxApps);

        if (apps.Count == 0)
        {
            CardDrops = remaining;
            Finish();
            return false;
        }

        Apply(apps, remaining);
        return true;
    }

    private async Task<IReadOnlyList<CardDropGame>?> ReadDropsAsync(CancellationToken runToken)
    {
        List<CardDropGame> drops = [];
        List<CardSet>? sets = [];
        long? xp = null;
        int pages = 1;

        try
        {
            for (int page = 1; page <= pages; page++)
            {
                if (page > 1)
                {
                    await _delay(BadgePageDelay, runToken).ConfigureAwait(false);
                }

                if (await _session.ReadBadgePageAsync(page, runToken).ConfigureAwait(false) is not { } html)
                {
                    return null;
                }

                pages = page == 1 ? BadgePage.ParsePageCount(html) : pages;
                xp = page == 1 ? BadgePage.ParseXp(html) : xp;
                drops.AddRange(BadgePage.ParseDrops(html));
                sets = BadgePage.AddCardSets(sets, html);
            }
        }
        catch (HttpRequestException exception)
        {
            _logger.Warning("Badges page unreachable: {Error}", exception.Message);
            return null;
        }
        catch (TaskCanceledException) when (!runToken.IsCancellationRequested)
        {
            // HttpClient's own timeout: a failed read to retry, not a stop.
            _logger.Warning("Badges page timed out");
            return null;
        }

        Badges = new BadgeSnapshot(xp, sets, DateTimeOffset.UtcNow);
        return drops;
    }

    private void Apply(IReadOnlyList<uint> apps, IReadOnlyList<CardDropGame> remaining)
    {
        IReadOnlyList<uint>? previous;

        lock (_appsGate)
        {
            // The toggle may have gone off during the read: the configured games keep the announced set.
            if (!_session.KeepFarming)
            {
                return;
            }

            CardDrops = remaining;
            previous = _farmApps;

            if (previous is not null && previous.SequenceEqual(apps))
            {
                return;
            }

            _farmApps = apps;
            _session.SwapAnnouncedApps(apps);
        }

        _session.OnFarming(apps, started: previous is null);
    }

    private void Finish()
    {
        bool wasFarming;

        lock (_appsGate)
        {
            wasFarming = _farmApps is not null;
            _farmApps = null;
            IsDone = true;
        }

        _session.OnFarmingDone(wasFarming);
    }
}
