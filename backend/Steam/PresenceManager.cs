using System.Globalization;
using System.Security.Cryptography;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Stats;
using Presence.Steam.Activity;
using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Serilog;

namespace Presence.Steam;

internal sealed record GamePlaytime(uint AppId, long Minutes, string? Name);

/// <summary>
/// Outcome of a free-license request: which apps Steam granted and the library
/// then showed (<paramref name="Granted"/>), and
/// which ones were never asked for because their giveaway only exists as a
/// store-side button (<paramref name="StoreOnly"/>) — the client session cannot
/// claim those, so silently counting them as added would be a lie.
/// </summary>
internal sealed record FreeLicenseResult(
    bool Ok,
    IReadOnlyList<uint> Granted,
    string Message,
    IReadOnlyList<uint>? StoreOnly = null,
    // Requested but not added: refused by Steam, or granted by Steam yet never
    // seen in the library.
    IReadOnlyList<uint>? Ungranted = null,
    // Why each ungranted app was not added.
    IReadOnlyDictionary<uint, string>? Reasons = null,
    // Requested but already in the account's library, so never asked for.
    IReadOnlyList<uint>? AlreadyOwned = null,
    // DLC whose base game the account does not own: Steam refuses those, so
    // they are never asked for and do not count as a failure.
    IReadOnlyList<uint>? NeedsBaseGame = null,
    // Past the account's hourly license budget: not asked for yet, retried at the next claim.
    IReadOnlyList<uint>? Waiting = null);

internal sealed record DailyPlaytime(string Date, long Minutes);

internal sealed record ConnectionCounters(
    long Connects,
    long Auths,
    long Disconnects,
    long SessionConflicts);

/// <summary>
/// Health of the stored refresh token: <c>missing</c> (never logged on, or the
/// token was rejected and deleted), <c>ok</c>, <c>expiring</c> within 7 days,
/// or <c>expired</c>. <paramref name="ExpiresAt"/> is Unix seconds, null when
/// unknown.
/// </summary>
internal sealed record TokenHealth(string State, long? ExpiresAt)
{
    public const string Missing = "missing";
    public const string Ok = "ok";
    public const string Expiring = "expiring";
    public const string Expired = "expired";
}

internal sealed record AccountSnapshot(
    WorkerStatus Status,
    string? LastError,
    string? PersonaName,
    string? PersonaState,
    string? ResolvedGameName,
    bool ManuallyPaused,
    long EmulatedMinutes,
    long? SteamPlaytimeMinutes,
    IReadOnlyList<GamePlaytime> EmulatedByGame,
    IReadOnlyList<DailyPlaytime> Daily,
    ConnectionCounters Counters,
    AchievementProgress? Achievements,
    TokenHealth Token,
    AccountHealth? Health,
    // Games still dropping trading cards; null until card farming read the badges.
    IReadOnlyList<CardDropGame>? CardDrops = null,
    // App id → end of its refund window; empty without a live session.
    IReadOnlyDictionary<uint, DateTimeOffset>? RefundableUntil = null);

/// <summary>
/// Starts, stops and tracks one <see cref="SteamPresenceWorker"/> per account.
/// </summary>
internal sealed class PresenceManager : IDisposable, IFreeLicenseClaimer, IAvatarHashSource, ILiveAccounts, IStoreSessions, IProgressAccounts, IAccountActivities
{
    /// <summary>A running worker and the cancellation source that stops it, which it owns.</summary>
    private sealed class ManagedWorker : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();

        public ManagedWorker(SteamPresenceWorker worker, Func<SteamPresenceWorker, CancellationToken, Task> run, ILogger logger)
        {
            Worker = worker;
            RunTask = Task.Run(() => run(worker, _stop.Token));
            RunTask.LogFailure(logger, "Worker crashed");
        }

        public SteamPresenceWorker Worker { get; }

        public Task RunTask { get; }

        public Task StopAsync() => _stop.CancelAsync();

        public void Dispose() => _stop.Dispose();
    }

    private readonly PresenceOptions _options;
    private readonly IAccountRepository _repository;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ManagedWorker> _workers = new(StringComparer.OrdinalIgnoreCase);

    private readonly PlaytimeStatsStore _stats;

    /// <summary>Wallet balance (cents) per account at the previous daily recap.</summary>
    private Dictionary<string, long> _recapWallet = new(StringComparer.OrdinalIgnoreCase);

    public PresenceManager(
        PresenceOptions options,
        IAccountRepository repository,
        SecretCipher cipher,
        IHttpClientFactory httpClientFactory,
        TimeProvider clock,
        DiscordNotifier notifier,
        ILogger logger)
    {
        _options = options;
        _clock = clock;
        _repository = repository;
        _cipher = cipher;
        _logger = logger;
        _achievementRates = new AchievementRates(httpClientFactory, clock, logger);
        _stats = new PlaytimeStatsStore(options.StatsPath, clock, logger);
        _notifier = notifier;
        string dataDir = Path.GetDirectoryName(options.StatsPath) ?? "/data";
        _gameNames = new GameNameResolver(
            Path.Combine(dataDir, "gamenames.json"), httpClientFactory.CreateClient(), clock, logger);
        _events = new EventLog(Path.Combine(dataDir, "events.json"), clock, logger);
        ClaimSessionFactory = CreateClaimSession;
    }

    /// <summary>How long a claim-only session may take to log on and read the license list.</summary>
    public static readonly TimeSpan ClaimLogonTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Opens the claim-only session of a stopped account; tests swap in a fake.</summary>
    public Func<AccountRecord, IClaimOnlySession> ClaimSessionFactory { get; init; }

    /// <summary>Claim-only sessions in progress, opened or not yet; guarded by <see cref="_gate"/>.</summary>
    private readonly Dictionary<string, IClaimOnlySession> _claimSessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// username → app id → owned, at the last library read (live or claim-only)
    /// plus what claims added since; guarded by <see cref="_gate"/>. In memory only:
    /// after a restart a stopped account's library is unknown until its next session.
    /// </summary>
    private readonly Dictionary<string, Dictionary<uint, bool>> _knownLibraries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>username → token file write time and reason of a claim-only logon Steam refused; guarded by <see cref="_gate"/>.</summary>
    private readonly Dictionary<string, (DateTime? WrittenAt, string Reason)> _rejectedTokens = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Runs a started worker; tests swap in one that never opens a Steam CM session.</summary>
    public Func<SteamPresenceWorker, CancellationToken, Task> RunWorker { get; init; } =
        (worker, cancellationToken) => worker.RunAsync(cancellationToken);

    private readonly DiscordNotifier _notifier;
    private readonly GameNameResolver _gameNames;
    private readonly EventLog _events;
    private readonly SecretCipher _cipher;
    private readonly TimeProvider _clock;
    private readonly AchievementRates _achievementRates;

    /// <summary>Per account, so a worker restart does not report the same failed claims again.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ReportedClaimFailures> _claimFailures =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>username → (token file mtime, parsed expiry), so the JWT is parsed only on change.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<
        string, (DateTime WrittenAt, DateTimeOffset? Expiry)> _tokenExpiry =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ActivityEvent> GetRecentEvents(int limit) => _events.GetRecent(limit);

    /// <summary>Writes pending playtime to disk — call on shutdown, after the workers stopped.</summary>
    public void FlushStats() => _stats.Flush();

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (ManagedWorker managed in _workers.Values)
            {
                managed.Dispose();
            }

            _workers.Clear();

            // Normally logged off by StopAllAsync already; a second DisposeAsync is a no-op.
            foreach (IClaimOnlySession session in _claimSessions.Values)
            {
                session.DisposeAsync().AsTask().LogFailure(_logger, "Claim-only session did not log off");
            }
        }

        _stats.Dispose();
    }

    /// <summary>
    /// Re-reads stats, activity and game names after a restore replaced their
    /// files, so the next flush does not write the old ones back.
    /// </summary>
    public void ReloadData()
    {
        _stats.Reload();
        _events.Reload();
        _gameNames.Reload();
    }

    /// <summary>
    /// Starts the auto-start accounts, then reports the roster on Discord once
    /// the workers have had time to log on — sending it any earlier would just
    /// report every account as stopped.
    /// </summary>
    public async Task StartAndAnnounceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await StartAllAutoStartAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(20), _clock, cancellationToken).ConfigureAwait(false);
            NotifyAppStarted();
        }
        catch (OperationCanceledException)
        {
            // shutting down before the roster could be sent
        }
    }

    private void NotifyAppStarted()
    {
        IReadOnlyList<DiscordNotifier.Embed> roster = ComposeRoster();
        _notifier.NotifyBatch(roster, feedSummary: roster[0]);
    }

    /// <summary>The "Presence started" message: a summary, then one embed per account.</summary>
    public IReadOnlyList<DiscordNotifier.Embed> ComposeRoster()
    {
        IReadOnlyList<AccountRecord> accounts = _repository.GetAll();
        int live = accounts.Count(account => IsRunning(account.Username));

        List<DiscordNotifier.Embed> embeds =
        [
            new DiscordNotifier.Embed(
                "Presence started",
                string.Empty,
                DiscordNotifier.Green,
                Fields:
                [
                    ("Accounts", $"**{accounts.Count}**"),
                    ("Running", $"**{live}**"),
                ]),
        ];

        foreach (AccountRecord account in accounts)
        {
            AccountSnapshot snapshot = GetSnapshot(account);
            string status = snapshot.Status == WorkerStatus.Stopped && !account.AutoStart
                ? "Stopped — auto-start off"
                : PresenceEmbeds.Humanize(snapshot.Status.ToString());
            string played = Played(account, snapshot, snapshot.EmulatedMinutes);

            DiscordNotifier.Embed card = CardOf(account, snapshot).Embed(
                string.Empty,
                snapshot.LastError is { } error ? $"{played}\n{error}" : played,
                StatusColor(snapshot.Status),
                fields: [("Status", status), ("Profile", account.Profile.ToString())]);
            embeds.Add(card with { Username = account.Username });
        }

        return embeds;
    }

    private PlayerCard CardOf(AccountRecord account, AccountSnapshot snapshot) =>
        new(snapshot.PersonaName ?? account.Username, GetAvatarHash(account.Username), GetSteamId64(account.Username));

    /// <summary>"**1.5 h** on [Game](store)": the time and the account's main game.</summary>
    private static string Played(AccountRecord account, AccountSnapshot snapshot, long minutes) =>
        $"**{PresenceEmbeds.FormatMinutes(minutes)}** on "
        + PresenceEmbeds.StoreLink(account.AppId, account.GameName ?? snapshot.ResolvedGameName ?? $"App {account.AppId}");

    private static uint StatusColor(WorkerStatus status) => status switch
    {
        WorkerStatus.InGame => DiscordNotifier.Green,
        WorkerStatus.Connecting or WorkerStatus.Authenticating => DiscordNotifier.Orange,
        WorkerStatus.PlayingElsewhere or WorkerStatus.InUseElsewhere => DiscordNotifier.Pink,
        WorkerStatus.Error => DiscordNotifier.Red,
        _ => DiscordNotifier.Gray,
    };

    public void NotifyAppStopping()
    {
        _notifier.NotifyBatch([
            new DiscordNotifier.Embed(
                "Presence stopping",
                "Every presence session ended.",
                DiscordNotifier.Orange),
        ]);
    }

    public bool SetManualPause(string username, bool paused)
    {
        lock (_gate)
        {
            if (_workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted)
            {
                managed.Worker.SetManualPause(paused);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Pushes edited settings into the running worker so a game change takes
    /// effect on the live session — no stop/start, so Steam is not asked for a
    /// fresh logon. False when the account has no live worker (nothing to do:
    /// the next start reads the stored record anyway).
    /// </summary>
    public async Task<bool> ApplyUpdateAsync(AccountRecord updated)
    {
        SteamPresenceWorker? worker;

        lock (_gate)
        {
            worker = _workers.TryGetValue(updated.Username, out ManagedWorker? managed)
                && !managed.RunTask.IsCompleted
                    ? managed.Worker
                    : null;
        }

        if (worker is null)
        {
            return false;
        }

        // The worker shuts itself down when the update leaves no game to
        // announce; join it so the entry doesn't linger as "running".
        if (!worker.ApplyAccountUpdate(updated))
        {
            await StopAsync(updated.Username).ConfigureAwait(false);
        }

        return true;
    }

    public string? GetAvatarHash(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed)
                ? managed.Worker.AvatarHash
                : null;
        }
    }

    public ulong? GetSteamId64(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed)
                ? managed.Worker.SteamId64
                : null;
        }
    }

    public AccountSnapshot GetSnapshot(AccountRecord account)
    {
        string username = account.Username;
        SteamPresenceWorker? worker;

        lock (_gate)
        {
            worker = _workers.TryGetValue(username, out ManagedWorker? managed)
                ? managed.Worker
                : null;
        }

        long liveSeconds = worker?.InGameSince is { } start
            ? (long)(_clock.GetUtcNow() - start).TotalSeconds
            : 0;

        Dictionary<uint, long> byGame = new(_stats.GetBreakdown(username));

        if (liveSeconds > 0 && worker is not null)
        {
            byGame[worker.AppId] = byGame.GetValueOrDefault(worker.AppId) + liveSeconds;
        }

        var daily = _stats.GetDaily(username, 14)
            .Select((entry, index) => new DailyPlaytime(
                entry.Key,
                (entry.Value + (index == 13 ? liveSeconds : 0)) / 60))
            .ToList();

        IReadOnlyDictionary<string, long> counters = _stats.GetCounters(username);

        return new AccountSnapshot(
            worker?.Status ?? WorkerStatus.Stopped,
            worker?.LastError,
            worker?.PersonaName,
            worker?.PersonaState,
            _gameNames.GetName(account.AppId),
            worker?.IsManuallyPaused ?? false,
            byGame.GetValueOrDefault(account.AppId) / 60,
            worker?.SteamPlaytimeMinutes,
            byGame.OrderByDescending(pair => pair.Value)
                .Select(pair => new GamePlaytime(
                    pair.Key,
                    pair.Value / 60,
                    pair.Key == account.AppId
                        ? (account.GameName ?? _gameNames.GetName(pair.Key))
                        : _gameNames.GetName(pair.Key)))
                .ToList(),
            daily,
            new ConnectionCounters(
                counters.GetValueOrDefault(PlaytimeStatsStore.CounterConnects),
                counters.GetValueOrDefault(PlaytimeStatsStore.CounterAuths),
                counters.GetValueOrDefault(PlaytimeStatsStore.CounterDisconnects),
                counters.GetValueOrDefault(PlaytimeStatsStore.CounterSessionConflicts)),
            BuildAchievementProgress(worker, account.PinnedAchievement),
            GetTokenHealth(username),
            worker?.Health,
            worker?.CardDrops,
            worker?.RefundableUntil);
    }

    /// <summary>
    /// Reads the stored refresh token's expiry so the UI can warn before an
    /// account dies silently. The token file is only parsed when it changes on
    /// disk — this runs once per account per SSE tick.
    /// </summary>
    private TokenHealth GetTokenHealth(string username)
    {
        string path = Path.Combine(_options.TokenDirectory, $"{username}.token");
        DateTime writtenAt;

        try
        {
            if (!File.Exists(path))
            {
                _tokenExpiry.TryRemove(username, out _);
                return new TokenHealth(TokenHealth.Missing, null);
            }

            writtenAt = File.GetLastWriteTimeUtc(path);
        }
        catch (IOException)
        {
            return new TokenHealth(TokenHealth.Missing, null);
        }

        if (!_tokenExpiry.TryGetValue(username, out (DateTime WrittenAt, DateTimeOffset? Expiry) cached)
            || cached.WrittenAt != writtenAt)
        {
            string tokenPath = path;
            var store = new FileTokenStore(
                tokenPath, _cipher, _logger.ForContext("Account", username));
            cached = (writtenAt, SteamTokens.GetExpiry(store.Load()));
            _tokenExpiry[username] = cached;
        }

        if (cached.Expiry is not { } expiry)
        {
            // A token exists but its expiry can't be read: treat it as usable.
            return new TokenHealth(TokenHealth.Ok, null);
        }

        TimeSpan remaining = expiry - _clock.GetUtcNow();
        string state = remaining <= TimeSpan.Zero
            ? TokenHealth.Expired
            : remaining <= TimeSpan.FromDays(7)
                ? TokenHealth.Expiring
                : TokenHealth.Ok;

        return new TokenHealth(state, expiry.ToUnixTimeSeconds());
    }

    /// <summary>
    /// Counts + the pinned achievement only: the full list would bloat every
    /// SSE frame, so the profile page fetches it separately and re-fetches when
    /// these counts move.
    /// </summary>
    private static AchievementProgress? BuildAchievementProgress(
        SteamPresenceWorker? worker,
        string? pinnedApiName)
    {
        IReadOnlyList<AchievementInfo> achievements = worker?.Achievements ?? [];

        if (achievements.Count == 0)
        {
            return null;
        }

        return new AchievementProgress(
            achievements.Count(achievement => achievement.Unlocked),
            achievements.Count,
            pinnedApiName is null
                ? null
                : achievements.FirstOrDefault(achievement => achievement.ApiName == pinnedApiName));
    }

    /// <summary>
    /// Achievements of the account's app, easiest first. Empty while the worker
    /// is stopped or has not read them yet.
    /// </summary>
    public IReadOnlyList<AchievementInfo> GetAchievements(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed)
                ? managed.Worker.Achievements
                : [];
        }
    }

    /// <summary>
    /// Claims the free-to-play licenses of the given apps on a running account,
    /// or on one in a claim-only session. Only the ids passed in are requested —
    /// no catalog is walked. <paramref name="freePackages"/> (app id → free
    /// package id) lets a free-to-keep promotion fall back to the store-side claim.
    /// </summary>
    public async Task<FreeLicenseResult> RequestFreeLicensesAsync(
        string username,
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null)
    {
        ILicenseSession? session;

        lock (_gate)
        {
            session = _workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted
                ? managed.Worker
                : _claimSessions.GetValueOrDefault(username);
        }

        if (session is null)
        {
            return new FreeLicenseResult(false, [], "Account is not running — start it first");
        }

        FreeLicenseResult result = await session.RequestFreeLicensesAsync(appIds, freePackages).ConfigureAwait(false);
        Ledger?.RecordClaimed(username, result.Granted, _gameNames.GetName);
        return result;
    }

    /// <summary>Licenses Presence added, so only those can be removed; null in tests that do not need it.</summary>
    public StoreLedger? Ledger { get; init; }

    /// <summary>The hourly license requests of each account, shared with the free-DLC claimer; null = unlimited.</summary>
    public LicenseBudget? Budget { get; init; }

    public IReadOnlyCollection<uint> RemovedByOwner(string username) => Ledger?.Get(username).Removed ?? [];

    public int TakeLicenseRequests(string username, int wanted) => Budget?.Take(username, wanted) ?? wanted;

    public IStoreSession? FindStore(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted
                ? managed.Worker.Store
                : (_claimSessions.GetValueOrDefault(username) as ClaimOnlySession)?.Store;
        }
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages)
    {
        List<(string Username, ILicenseSession Session)> live;

        lock (_gate)
        {
            live = LiveLicenseSessions();
        }

        // One Steam read per account, all at once: a slow account must not hold up the others.
        IReadOnlyList<uint>?[] owned = await Task.WhenAll(
            live.Select(entry => entry.Session.OwnedAmongAsync(appIds, freePackages))).ConfigureAwait(false);

        lock (_gate)
        {
            foreach (((string username, _), IReadOnlyList<uint>? read) in live.Zip(owned))
            {
                if (read is not null)
                {
                    RememberLocked(username, appIds, read);
                }
            }

            // Live reads were just remembered: a stopped account answers from its last read.
            return _knownLibraries.Keys
                .Select(username => (Username: username, Owned: KnownOwnedAmongLocked(username, appIds)))
                .Where(entry => entry.Owned is not null)
                .ToDictionary(
                    entry => entry.Username,
                    IReadOnlyList<uint> (entry) => entry.Owned ?? [],
                    StringComparer.OrdinalIgnoreCase);
        }
    }

    public IReadOnlyList<uint>? KnownOwnedAmong(string username, IReadOnlyList<uint> appIds)
    {
        lock (_gate)
        {
            return KnownOwnedAmongLocked(username, appIds);
        }
    }

    /// <summary>Call under <see cref="_gate"/>.</summary>
    private List<uint>? KnownOwnedAmongLocked(string username, IReadOnlyList<uint> appIds) =>
        _knownLibraries.TryGetValue(username, out Dictionary<uint, bool>? known) && appIds.All(known.ContainsKey)
            ? [.. appIds.Where(appId => known[appId])]
            : null;

    /// <summary>Call under <see cref="_gate"/>.</summary>
    private void RememberLocked(string username, IEnumerable<uint> appIds, IReadOnlyCollection<uint> owned)
    {
        if (!_knownLibraries.TryGetValue(username, out Dictionary<uint, bool>? known))
        {
            known = [];
            _knownLibraries[username] = known;
        }

        foreach (uint appId in appIds)
        {
            known[appId] = owned.Contains(appId);
        }
    }

    /// <summary>What a claim added is owned from now on, even once the account stops.</summary>
    private FreeLicenseResult Learned(string username, FreeLicenseResult result)
    {
        lock (_gate)
        {
            RememberLocked(username, result.Granted, result.Granted);
        }

        return result;
    }

    /// <summary>Running workers, then claim-only sessions. Call under <see cref="_gate"/>.</summary>
    private List<(string Username, ILicenseSession Session)> LiveLicenseSessions() =>
    [
        .. _workers
            .Where(entry => !entry.Value.RunTask.IsCompleted)
            .Select(entry => (entry.Key, (ILicenseSession)entry.Value.Worker)),
        .. _claimSessions.Select(entry => (entry.Key, (ILicenseSession)entry.Value)),
    ];

    /// <summary>True while a claim-only session holds the account: starting or deleting it waits.</summary>
    public bool IsClaiming(string username)
    {
        lock (_gate)
        {
            return _claimSessions.ContainsKey(username);
        }
    }

    /// <summary>
    /// Runs <paramref name="claim"/> on the account: on its live worker when it
    /// runs (or is starting), else in a short claim-only session that logs on
    /// with the stored token, claims, then logs off — the account stays stopped
    /// and never shows in-game. A stopped account that cannot be reached comes
    /// back as a failed result that says why.
    /// </summary>
    public async Task<FreeLicenseResult> WithClaimSessionAsync(
        string username,
        Func<Task<FreeLicenseResult>> claim,
        CancellationToken cancellationToken)
    {
        AccountRecord? account = _repository.Find(username);
        string? refusal = account is null ? $"Unknown account '{username}'" : ClaimSessionRefusal(username);
        IClaimOnlySession? session = null;
        bool live;

        // One decision under the lock: the account runs, or it gets this host's
        // only session for it — two with the same LoginID would kick each other off.
        lock (_gate)
        {
            live = _workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted;

            if (!live && refusal is null && account is not null && !_claimSessions.ContainsKey(username))
            {
                session = ClaimSessionFactory(account);
                _claimSessions[username] = session;
            }
        }

        if (live)
        {
            return Learned(username, await claim().WaitAsync(cancellationToken).ConfigureAwait(false));
        }

        if (session is null)
        {
            return Unclaimed(refusal ?? "A claim is already running on this account");
        }

        try
        {
            return Learned(username, await ClaimInSessionAsync(username, session, claim, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            lock (_gate)
            {
                _claimSessions.Remove(username);
            }

            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Logs on within <see cref="ClaimLogonTimeout"/>, then claims.</summary>
    private async Task<FreeLicenseResult> ClaimInSessionAsync(
        string username,
        IClaimOnlySession session,
        Func<Task<FreeLicenseResult>> claim,
        CancellationToken cancellationToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<ClaimLogonFailure?> open = session.OpenAsync();
        Task first = await Task.WhenAny(open, Task.Delay(ClaimLogonTimeout, _clock, timer.Token)).ConfigureAwait(false);
        await timer.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (first != open)
        {
            return Unclaimed($"Steam did not log the account on within {ClaimLogonTimeout.TotalSeconds:0} s");
        }

        if (await open.ConfigureAwait(false) is not { } failure)
        {
            return await claim().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (failure.TokenRejected)
        {
            DateTime? writtenAt = TokenWrittenAt(username);

            lock (_gate)
            {
                _rejectedTokens[username] = (writtenAt, failure.Reason);
            }
        }

        return Unclaimed(failure.Reason);
    }

    /// <summary>
    /// Why a stopped account cannot open a claim-only session; null when it
    /// can. A token Steam refused is not tried again until a re-link writes a new one.
    /// </summary>
    private string? ClaimSessionRefusal(string username)
    {
        string? health = GetTokenHealth(username).State switch
        {
            TokenHealth.Missing => "No refresh token — re-link the account with a QR code",
            TokenHealth.Expired => "Refresh token expired — re-link the account with a QR code",
            _ => null,
        };

        if (health is not null)
        {
            return health;
        }

        DateTime? writtenAt = TokenWrittenAt(username);

        lock (_gate)
        {
            return _rejectedTokens.TryGetValue(username, out (DateTime? WrittenAt, string Reason) rejected)
                && rejected.WrittenAt == writtenAt
                    ? rejected.Reason
                    : null;
        }
    }

    private DateTime? TokenWrittenAt(string username)
    {
        try
        {
            return File.GetLastWriteTimeUtc(Path.Combine(_options.TokenDirectory, $"{username}.token"));
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static FreeLicenseResult Unclaimed(string reason) => new(false, [], reason);

    /// <summary>A claim-only worker: same token store, notifier and claim-failure memory as the account's own worker.</summary>
    private ClaimOnlySession CreateClaimSession(AccountRecord account)
    {
        ILogger accountLogger = _logger.ForContext("Account", account.Username);
        return new ClaimOnlySession(NewWorker(account, accountLogger, claimOnly: true), accountLogger);
    }

    public ILiveAccount? FindLive(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted
                ? managed.Worker.Live
                : null;
        }
    }

    public IProgressAccount? FindProgress(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted
                ? managed.Worker.Progress
                : null;
        }
    }

    public IAccountActivity? FindActivity(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted
                ? managed.Worker.Activity
                : null;
        }
    }

    public bool IsRunning(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed) && !managed.RunTask.IsCompleted;
        }
    }

    /// <summary>
    /// Called with the username once a started account's session is ready to
    /// claim licenses. Null until <c>Program</c> sets it.
    /// </summary>
    public Func<string, Task>? FirstLogonHandler { get; set; }

    /// <summary>Accounts with a live worker right now — the ones a claim can reach.</summary>
    public IReadOnlyList<string> RunningUsernames
    {
        get
        {
            lock (_gate)
            {
                return _workers
                    .Where(entry => !entry.Value.RunTask.IsCompleted)
                    .Select(entry => entry.Key)
                    .ToList();
            }
        }
    }

    public (WorkerStatus Status, string? LastError) GetStatus(string username)
    {
        lock (_gate)
        {
            return _workers.TryGetValue(username, out ManagedWorker? managed)
                ? (managed.Worker.Status, managed.Worker.LastError)
                : (WorkerStatus.Stopped, null);
        }
    }

    public bool Start(string username)
    {
        AccountRecord? account = _repository.Find(username);

        // AppId 0 = account created but no game picked yet; nothing to announce.
        if (account is null || account.AppId == 0)
        {
            return false;
        }

        lock (_gate)
        {
            if (_workers.TryGetValue(username, out ManagedWorker? existing) && !existing.RunTask.IsCompleted)
            {
                return true; // already running
            }

            if (_claimSessions.ContainsKey(username))
            {
                return false; // a second logon from this host would kick the claim-only session off
            }

            ILogger accountLogger = _logger.ForContext("Account", account.Username);
            SteamPresenceWorker worker = NewWorker(account, accountLogger, claimOnly: false);
            worker.FirstLogon = () => FirstLogonHandler?.Invoke(username) ?? Task.CompletedTask;

            existing?.Dispose();
            _workers[username] = new ManagedWorker(worker, RunWorker, accountLogger);
            _logger.Information("Started worker for {Account}", account.Username);
            return true;
        }
    }

    private SteamPresenceWorker NewWorker(AccountRecord account, ILogger accountLogger, bool claimOnly)
    {
        IGamePresenceAnnouncer announcer = new GamePresenceAnnouncer(
            [account.AppId, .. account.ExtraAppIds],
            account.RichPresence,
            account.CustomGameTitle,
            wait => Task.Delay(wait),
            accountLogger);

        return new SteamPresenceWorker(
            account,
            _options.ReconnectDelay,
            TokenStoreFor(account.Username, accountLogger),
            announcer,
            _stats,
            _notifier,
            _gameNames,
            _events,
            _achievementRates,
            _clock,
            accountLogger,
            claimOnly)
        {
            ClaimFailures = _claimFailures.GetOrAdd(account.Username, static _ => new ReportedClaimFailures()),
        };
    }

    public async Task<bool> StopAsync(string username)
    {
        ManagedWorker? managed;

        lock (_gate)
        {
            _workers.TryGetValue(username, out managed);
        }

        if (managed is null || managed.RunTask.IsCompleted)
        {
            return false;
        }

        await managed.StopAsync().ConfigureAwait(false);
        // Waits up to 10 s; neither a timeout nor the worker's own failure fails the stop.
        await managed.RunTask.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _logger.Information("Stopped worker for {Account}", username);
        return true;
    }

    /// <summary>Stops the account and deletes its token and stats; false, and nothing deleted, while a claim-only session holds it.</summary>
    public async Task<bool> DeleteAsync(string username)
    {
        if (IsClaiming(username))
        {
            return false;
        }

        await StopAsync(username).ConfigureAwait(false);

        lock (_gate)
        {
            if (_workers.Remove(username, out ManagedWorker? removed))
            {
                removed.Dispose();
            }

            _knownLibraries.Remove(username);
            _rejectedTokens.Remove(username);
        }

        TokenStoreFor(username, _logger.ForContext("Account", username)).Delete();
        _stats.Delete(username);
        return true;
    }

    /// <summary>
    /// Stores the refresh token of an account linked by QR code; false when it
    /// could not be written. A running worker restarts so it logs on with the new token.
    /// </summary>
    public async Task<bool> SaveLinkedTokenAsync(string username, string refreshToken)
    {
        if (!TokenStoreFor(username, _logger.ForContext("Account", username)).Save(refreshToken))
        {
            return false;
        }

        Task? running;

        lock (_gate)
        {
            running = _workers.GetValueOrDefault(username)?.RunTask;
        }

        if (!await StopAsync(username).ConfigureAwait(false))
        {
            return true;
        }

        // Start keeps a run that has not ended yet, so it would not log on with the new token.
        if (running?.IsCompleted == false)
        {
            _logger.Error(
                "Worker for {Account} did not stop in time and was not restarted; restart it to log on with the linked token",
                username);
            return true;
        }

        Start(username);
        return true;
    }

    /// <summary>
    /// SteamID64 of the account as linked: from its session, else from its
    /// stored refresh token; null when neither tells.
    /// </summary>
    public ulong? LinkedSteamId(string username) =>
        GetSteamId64(username)
        ?? SteamTokens.GetSteamId(TokenStoreFor(username, _logger.ForContext("Account", username)).Load());

    /// <summary>The account's refresh token file, which the worker, the QR link and the delete share.</summary>
    private FileTokenStore TokenStoreFor(string username, ILogger logger) =>
        new(Path.Combine(_options.TokenDirectory, $"{username}.token"), _cipher, logger);

    /// <summary>Posts a Discord recap of yesterday's emulated time every day at 08:00 UTC.</summary>
    public async Task RunDailyRecapLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                DateTimeOffset now = _clock.GetUtcNow();

                await Task.Delay(NextDailyRecapUtc(now) - now, _clock, cancellationToken).ConfigureAwait(false);
                SendDailyRecap();
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>The next 08:00 UTC strictly after <paramref name="nowUtc"/>.</summary>
    public static DateTimeOffset NextDailyRecapUtc(DateTimeOffset nowUtc)
    {
        DateTimeOffset today8 = new DateTimeOffset(nowUtc.UtcDateTime.Date, TimeSpan.Zero).AddHours(8);
        return nowUtc < today8 ? today8 : today8.AddDays(1);
    }

    private void SendDailyRecap()
    {
        IReadOnlyList<DiscordNotifier.Embed> embeds = ComposeDailyRecap();

        if (embeds.Count > 0)
        {
            _notifier.NotifyBatch(embeds, feedSummary: embeds[0]);
        }
    }

    /// <summary>
    /// A summary of yesterday, then one short card per account coloured by its
    /// health; empty with no account. Today's wallet balances become the
    /// baseline of the next recap.
    /// </summary>
    public IReadOnlyList<DiscordNotifier.Embed> ComposeDailyRecap()
    {
        IReadOnlyList<AccountRecord> accounts = _repository.GetAll();

        if (accounts.Count == 0)
        {
            return [];
        }

        long totalMinutes = 0;
        int inGame = 0;
        List<DiscordNotifier.Embed> cards = new();
        Dictionary<string, long> walletNow = new(StringComparer.OrdinalIgnoreCase);

        foreach (AccountRecord account in accounts)
        {
            // GetDaily(2) = [yesterday, today]
            long minutes = _stats.GetDaily(account.Username, 2)[0].Value / 60;
            totalMinutes += minutes;

            AccountSnapshot snapshot = GetSnapshot(account);
            inGame += snapshot.Status == WorkerStatus.InGame ? 1 : 0;
            cards.Add(RecapCard(account, snapshot, minutes));

            if (snapshot.Health?.WalletCents is { } cents)
            {
                walletNow[account.Username] = cents;
            }
        }

        // The next recap reports the wallet change against today's balances.
        _recapWallet = walletNow;

        int attention = cards.Count(card => card.Color != DiscordNotifier.Green);
        DateTimeOffset yesterday = _clock.GetUtcNow().AddDays(-1);

        return
        [
            new DiscordNotifier.Embed(
                $"Daily recap · {yesterday.ToString("dddd d MMMM", CultureInfo.InvariantCulture)}",
                attention switch
                {
                    0 => "Every account is healthy.",
                    1 => "**1** account needs attention.",
                    _ => $"**{attention}** accounts need attention.",
                },
                DiscordNotifier.Pink,
                Fields:
                [
                    ("Accounts", $"**{accounts.Count}**"),
                    ("In game", $"**{inGame}**"),
                    ("Emulated", $"**{PresenceEmbeds.FormatMinutes(totalMinutes)}**"),
                ]),
            .. cards,
        ];
    }

    private DiscordNotifier.Embed RecapCard(AccountRecord account, AccountSnapshot snapshot, long minutes)
    {
        string wallet = snapshot.Health is { } health
            ? HealthChanges.WalletSummary(
                health,
                _recapWallet.TryGetValue(account.Username, out long previous) ? previous : null) ?? "—"
            : "—";

        DiscordNotifier.Embed card = CardOf(account, snapshot).Embed(
            string.Empty,
            Played(account, snapshot, minutes),
            HealthChanges.HealthColor(snapshot.Health, snapshot.Token),
            fields:
            [
                ("Status", PresenceEmbeds.Humanize(snapshot.Status.ToString())),
                ("Wallet", wallet),
                ("Health", HealthChanges.HealthLine(snapshot.Health, snapshot.Token)),
            ]);
        return card with { Username = account.Username };
    }

    public Task StartAllAutoStartAsync(CancellationToken cancellationToken) =>
        StartStaggeredAsync([.. _repository.GetAll().Where(account => account.AutoStart && account.AppId > 0)], cancellationToken);

    /// <summary>
    /// Starts every stopped account that has a game, spaced out like at
    /// start-up; returns their names. The first starts before this returns,
    /// the others in the background.
    /// </summary>
    public IReadOnlyList<string> StartAll(CancellationToken cancellationToken)
    {
        List<AccountRecord> stopped = [.. _repository.GetAll().Where(account => account.AppId > 0 && !IsRunning(account.Username))];
        StartStaggeredAsync(stopped, cancellationToken).LogFailure(_logger, "Starting every account failed");
        return [.. stopped.Select(account => account.Username)];
    }

    /// <summary>Stops every running account; claim-only sessions finish their claim.</summary>
    public async Task StopAllWorkersAsync()
    {
        foreach (string username in RunningUsernames)
        {
            await StopAsync(username).ConfigureAwait(false);
        }
    }

    private async Task StartStaggeredAsync(IReadOnlyList<AccountRecord> accounts, CancellationToken cancellationToken)
    {
        bool first = true;

        foreach (AccountRecord account in accounts)
        {
            if (!first)
            {
                // Stagger + jitter so accounts don't all log on at the same instant.
                TimeSpan stagger =
                    _options.StartStagger + TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32(0, 4000));
                await Task.Delay(stagger, cancellationToken).ConfigureAwait(false);
            }

            first = false;
            Start(account.Username);
        }
    }

    /// <summary>Stops every worker and logs off every claim-only session; their claims end with the reason.</summary>
    public async Task StopAllAsync()
    {
        List<string> usernames;
        List<IClaimOnlySession> claiming;

        lock (_gate)
        {
            usernames = _workers.Keys.ToList();
            claiming = [.. _claimSessions.Values];
        }

        await Task.WhenAll(usernames.Select(StopAsync)).ConfigureAwait(false);
        await Task.WhenAll(claiming.Select(session => session.DisposeAsync().AsTask())).ConfigureAwait(false);
    }
}
