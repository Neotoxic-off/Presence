using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Notifications;
using Presence.Stats;
using Presence.Steam.Activity;
using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Serilog;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// Owns one Steam client lifecycle for one account: connect, authenticate,
/// announce presence, and reconnect until cancellation. One instance per run.
/// </summary>
internal sealed class SteamPresenceWorker : ICardFarmSession, ILicenseSession, IActivityHost
{
    private const string LiveSession =
        "SteamKit2 callback or timer of a live Steam CM session, which tests cannot open; "
        + "its decisions live in SessionRules, PlaytimeGoals, TokenExpiryCheck, AchievementUnlocks, "
        + "FreeLicenseOutcome, PresenceEmbeds and CardFarmer, which are tested.";

    private const string NoRefreshToken = "No refresh token — re-link the account with a QR code";

    /// <summary>
    /// Live account settings. Swapped in place by <see cref="ApplyAccountUpdate"/>
    /// so a game change reaches the running session without a reconnect.
    /// </summary>
    private AccountRecord _account;

    private readonly TimeSpan _reconnectDelay;
    private readonly ITokenStore _tokenStore;
    /// <summary>The configured announcer, minus the apps held for the family.</summary>
    private readonly FamilyHoldAnnouncer _announcer;
    private readonly ILogger _logger;

    private readonly SteamClient _client;
    private readonly CallbackManager _callbacks;
    private readonly SteamUser _user;
    private readonly SteamFriends _friends;
    private readonly UserStatsHandler _userStats;
    private readonly AchievementRates _achievementRates;

    private readonly PlaytimeStatsStore _statsStore;
    private readonly DiscordNotifier _notifier;
    private readonly GameNameResolver _gameNames;
    private readonly EventLog _events;

    /// <summary>
    /// Apps still being announced: every one of them collects playtime, and an
    /// app drops out of the list as soon as it reaches its own goal.
    /// </summary>
    private readonly List<uint> _activeApps;

    /// <summary>
    /// Guards <see cref="_activeApps"/>: the goal check runs on the callback
    /// thread while a live game swap comes in from the API thread.
    /// </summary>
    private readonly Lock _appsGate = new();

    /// <summary>A short session that only claims free licenses: see <see cref="ClaimOnlySession"/>.</summary>
    private readonly bool _claimOnly;

    /// <summary>Achievements already unlocked at the previous refresh.</summary>
    private readonly AchievementUnlocks _unlocks = new();

    private bool _running = true;
    private bool _stopping;

    /// <summary>Set when the session drops itself to log on again with a renewed refresh token.</summary>
    private bool _logOnAgain;

    /// <summary>Set when the session drops itself because Steam left a logon hanging: it retries with backoff.</summary>
    private volatile bool _logonOverdue;
    private readonly LogonWatchdog _logonWatchdog;
    private bool _sessionConflict;
    private bool _logonThrottled;
    private DateTimeOffset _lastLogonAt = DateTimeOffset.MinValue;
    private volatile bool _conflictEpisodeOpen;
    private volatile bool _recoveryPending;
    private volatile bool _manualPaused;
    private volatile bool _playingElsewhere;
    private int _reconnectAttempts;

    public WorkerStatus Status { get; private set; } = WorkerStatus.Stopped;

    public string? LastError { get; private set; }

    /// <summary>A claim-only logon that Steam refused for the stored token itself.</summary>
    public bool TokenRejected { get; private set; }

    /// <summary>Start of the current in-game session, when one is active.</summary>
    public DateTimeOffset? InGameSince { get; private set; }

    /// <summary>Steam's own total playtime for the announced app, in minutes.</summary>
    public long? SteamPlaytimeMinutes { get; private set; }

    /// <summary>In-game display name (persona), known once logged on.</summary>
    public string? PersonaName { get; private set; }

    /// <summary>Current Steam presence state (Online / Away / Snooze …).</summary>
    public string? PersonaState { get; private set; }

    /// <summary>Hex SHA-1 of the current avatar, known once logged on.</summary>
    public string? AvatarHash { get; private set; }

    /// <summary>SteamID64 of the account, known once logged on.</summary>
    public ulong? SteamId64 { get; private set; }

    /// <summary>
    /// Achievements of the primary app for this account, easiest first (by the
    /// share of owners holding them). Empty until the first refresh lands.
    /// </summary>
    public IReadOnlyList<AchievementInfo> Achievements { get; private set; } = [];

    /// <summary>When the achievement list was last read from Steam.</summary>
    public DateTimeOffset? AchievementsUpdatedAt { get; private set; }

    private PlayerCard Card => new(PersonaName ?? _account.Username, AvatarHash, SteamId64);

    private DateTimeOffset _lastProfileRefresh = DateTimeOffset.MinValue;
    private readonly TokenExpiryCheck _tokenExpiry = new();
    private static readonly TimeSpan TokenRenewalInterval = TimeSpan.FromHours(24);
    private DateTimeOffset _lastTokenRenewal = DateTimeOffset.MinValue;

    public SteamPresenceWorker(
        AccountRecord account,
        TimeSpan reconnectDelay,
        ITokenStore tokenStore,
        IGamePresenceAnnouncer announcer,
        PlaytimeStatsStore statsStore,
        DiscordNotifier notifier,
        GameNameResolver gameNames,
        EventLog events,
        AchievementRates achievementRates,
        TimeProvider clock,
        ILogger logger,
        bool claimOnly = false)
    {
        _claimOnly = claimOnly;
        _achievementRates = achievementRates;
        _statsStore = statsStore;
        _notifier = notifier;
        _gameNames = gameNames;
        _events = events;
        _account = account;
        _reconnectDelay = reconnectDelay;
        _tokenStore = tokenStore;
        _announcer = new FamilyHoldAnnouncer(announcer);
        _announcer.SetOnlineStatus(account.OnlineStatus);
        _logger = logger;

        _client = new SteamClient();
        _client.AddHandler(new UserStatsHandler());
        _callbacks = new CallbackManager(_client);
        _user = _client.GetHandler<SteamUser>()!;
        _friends = _client.GetHandler<SteamFriends>()!;
        _userStats = _client.GetHandler<UserStatsHandler>()!;
        _userStats.Logger = logger;

        _callbacks.Subscribe<SteamUser.AccountInfoCallback>(OnAccountInfo);
        _callbacks.Subscribe<SteamFriends.PersonaStateCallback>(OnPersonaState);
        _callbacks.Subscribe<SteamApps.LicenseListCallback>(OnLicenseList);
        _web = new SteamWebSession(MintWebLoginAsync);
        _storeClaimer = new StoreLicenseClaimer(
            package => _web.PostFormAsync(StoreFreeLicense.UrlFor(package), StoreFreeLicense.Form, CancellationToken.None),
            wait => Task.Delay(wait),
            logger);
        _library = new AccountLibrary(ReadOwnedAppsAsync);
        _purchases = new RecentPurchases(clock);
        _store = new LiveStoreSession(_client, _library, logger);
        _licenseClaimer = new VerifiedLicenseClaimer(_library, ClaimOneAsync, wait => Task.Delay(wait));
        _farmer = new CardFarmer(this, _appsGate, (wait, token) => Task.Delay(wait, token), logger);
        _live = new LiveSteamAccount(_client, this, logger);
        _progress = new LiveProgressAccount(_client, _callbacks, this, _live, logger);

        _logonWatchdog = new LogonWatchdog(clock, claimOnly ? OnClaimSessionLogonOverdue : OnLogonOverdue);

        if (claimOnly)
        {
            // Log on, claim, log off: no game shown, no reconnect, no lifecycle or health alerts.
            _callbacks.Subscribe<SteamClient.ConnectedCallback>(OnClaimSessionConnected);
            _callbacks.Subscribe<SteamClient.DisconnectedCallback>(_ =>
            {
                _logonWatchdog.Stop();
                _running = false;
            });
            _callbacks.Subscribe<SteamUser.LoggedOnCallback>(OnClaimSessionLoggedOn);
            _callbacks.Subscribe<SteamUser.LoggedOffCallback>(
                callback => LastError = $"Steam ended the session: {callback.Result}");
        }
        else
        {
            _callbacks.Subscribe<SteamClient.ConnectedCallback>(OnConnected);
            _callbacks.Subscribe<SteamClient.DisconnectedCallback>(OnDisconnected);
            _callbacks.Subscribe<SteamUser.LoggedOnCallback>(OnLoggedOn);
            _callbacks.Subscribe<SteamUser.LoggedOffCallback>(OnLoggedOff);
            _callbacks.Subscribe<SteamUser.PlayingSessionStateCallback>(OnPlayingSessionState);

            // Account health: what the CM session pushes after logon.
            _client.AddHandler(new LimitedAccountHandler());
            _callbacks.Subscribe<SteamUser.WalletInfoCallback>(OnWalletInfo);
            _callbacks.Subscribe<SteamApps.VACStatusCallback>(OnVacStatus);
            _callbacks.Subscribe<LimitedAccountHandler.LimitedAccountCallback>(OnLimitedAccount);
            _callbacks.Subscribe<SteamUser.EmailAddrInfoCallback>(OnEmailAddressInfo);
            _callbacks.Subscribe<SteamFriends.PersonaChangeCallback>(OnPersonaChange);

            _activity = new AccountActivity(_client, _callbacks, this, clock, logger);
        }

        // Apps that already met their goal are never announced again, so a
        // restart doesn't quietly resume farming them.
        _activeApps = PlaytimeGoals.StillOpen(account, statsStore, announcer.AppIds);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _runToken = cancellationToken;

        if (!_claimOnly && _activeApps.Count == 0 && !_account.FarmCards)
        {
            _logger.Information("Every announced app already reached its goal — not connecting");
            _events.Add(_account.Username, "success", "All goals already reached — nothing to farm");
            Status = WorkerStatus.Stopped;
            return;
        }

        await RunSessionAsync(cancellationToken).ConfigureAwait(false);
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task RunSessionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.Register(() =>
        {
            _logger.Information("Stop requested, logging off");
            _stopping = true;
            _user.LogOff();
            _client.Disconnect();
        });

        Status = WorkerStatus.Connecting;

        if (_claimOnly)
        {
            _logger.Information("Connecting to Steam to claim free licenses only");
            _client.Connect();
        }
        else
        {
            _announcer.SetApps(_activeApps);
            _logger.Information("Connecting to Steam, announcing apps {AppIds}", _activeApps);
            _client.Connect();
            StartSessionLoops(cancellationToken);
        }

        while (_running)
        {
            await _callbacks.RunWaitCallbackAsync(CancellationToken.None).ConfigureAwait(false);
        }

        Status = LastError is null ? WorkerStatus.Stopped : WorkerStatus.Error;
        _logger.Information("Worker stopped");
    }

    /// <summary>The loops of a presence session: breaks, stats flush, persona, achievements, card farming.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void StartSessionLoops(CancellationToken cancellationToken)
    {
        if (_account.HumanizeHoursPerDay > 0 || _account.Profile != BehaviorProfile.Custom)
        {
            HumanizeLoopAsync(cancellationToken).LogFailure(_logger, "Humanized breaks stopped on an error");
        }

        FlushStatsLoopAsync(cancellationToken).LogFailure(_logger, "Stats flush stopped on an error");
        PersonaVariationLoopAsync(cancellationToken).LogFailure(_logger, "Persona variation stopped on an error");
        AchievementLoopAsync(cancellationToken).LogFailure(_logger, "Achievement refresh stopped on an error");

        if (_account.FarmCards)
        {
            _farmer.RunAsync(cancellationToken).LogFailure(_logger, "Card farming stopped on an error");
        }
    }

    /// <summary>
    /// Logs on with the stored refresh token. No LoginID is set, so SteamKit
    /// sends the host's obfuscated private IP: the owner's own Steam client, on
    /// another machine, keeps its session.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void LogOn(string refreshToken)
    {
        _logonWatchdog.Start();
        _user.LogOn(new SteamUser.LogOnDetails
        {
            Username = _account.Username,
            AccessToken = refreshToken,
            ShouldRememberPassword = true,
        });
    }

    /// <summary>Steam refused or ignored the logon without hanging up: hang up, so the reconnect starts.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnLogonOverdue()
    {
        _logger.Warning("No successful logon after {Timeout}, dropping the connection", LogonWatchdog.Timeout);

        // A refusal already said why.
        if (LastError is null)
        {
            OnSteamUnavailable(EResult.Timeout);
        }

        _logonOverdue = true;
        _client.Disconnect();
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnClaimSessionLogonOverdue()
    {
        LastError ??= "Steam did not answer the logon";
        _client.Disconnect();
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnClaimSessionConnected(SteamClient.ConnectedCallback callback)
    {
        if (_tokenStore.Load() is not { } refreshToken)
        {
            LastError = NoRefreshToken;
            _client.Disconnect();
            return;
        }

        LogOn(refreshToken);
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnClaimSessionLoggedOn(SteamUser.LoggedOnCallback callback)
    {
        if (callback.Result != EResult.OK)
        {
            // The token is left alone: a re-link may be writing a new one right now.
            TokenRejected = SessionRules.IsTokenRejected(callback.Result);
            LastError = TokenRejected
                ? $"Steam refused the stored token ({callback.Result}) — re-link the account with a QR code"
                : $"Steam refused the logon: {callback.Result}";
            _logger.Warning("Claim-only logon failed: {Result} / {ExtendedResult}", callback.Result, callback.ExtendedResult);
            return; // DisconnectedCallback follows and ends the session
        }

        _logonWatchdog.Stop();

        // Persona and avatar only, for the claim's Discord card: no game, no persona state is sent.
        SteamId64 = _client.SteamID?.ConvertToUInt64();
        RefreshProfile();
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnConnected(SteamClient.ConnectedCallback callback)
    {
        _logger.Information("Connected to Steam");
        Status = WorkerStatus.Authenticating;
        _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterConnects);

        if (_tokenStore.Load() is not { } refreshToken)
        {
            _logger.Error("No stored refresh token — re-link the account with a QR code");
            LastError = NoRefreshToken;
            _events.Add(_account.Username, "error", "No refresh token — re-link with a QR code");
            NotifyEvent(
                "Authentication failed",
                "No login is stored for this account. Re-link it with a QR code.",
                DiscordNotifier.Red);
            _stopping = true;
            _client.Disconnect();
            return;
        }

        LogOn(refreshToken);
    }

    /// <summary>A Steam outage, not an account problem: warn once per outage, then retry quietly.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnSteamUnavailable(EResult result)
    {
        LastError = SessionRules.SteamUnavailableError(result);
        _logger.Warning("Steam did not answer the logon: {Result}, retrying", result);

        // A healthy logon resets the attempts: 0 means the first failure of this outage.
        if (_reconnectAttempts > 0)
        {
            return;
        }

        _events.Add(_account.Username, "warning", $"Steam did not answer the logon ({result}), retrying");
        NotifyEvent(
            "Steam unavailable",
            "Steam did not answer the logon. Presence retries on its own, nothing to do.",
            DiscordNotifier.Orange,
            fields: [("Reason", PresenceEmbeds.Humanize(result.ToString()))]);
    }

    /// <summary>Steam limits logons from this address: warn once per episode, then wait it out quietly.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnLogonThrottled(EResult result)
    {
        _logonThrottled = true;
        LastError = $"Steam is limiting logons ({result}), retrying in 30 to 60 minutes";
        _logger.Warning("Steam is limiting logons: {Result}, retrying in 30 to 60 minutes", result);

        // A healthy logon resets the attempts: 0 means the first refusal of this episode.
        if (_reconnectAttempts > 0)
        {
            return;
        }

        _events.Add(_account.Username, "warning", $"Steam is limiting logons ({result}), retrying in 30 to 60 minutes");
        NotifyEvent(
            "Logons limited",
            "Steam refused the logon for too many attempts from this address. Presence waits 30 to 60 minutes before trying again, nothing to do.",
            DiscordNotifier.Orange,
            fields: [("Reason", PresenceEmbeds.Humanize(result.ToString()))]);
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnLoggedOn(SteamUser.LoggedOnCallback callback)
    {
        if (SessionRules.IsSteamUnavailable(callback.Result))
        {
            OnSteamUnavailable(callback.Result);
            return; // DisconnectedCallback follows and retries with backoff
        }

        if (SessionRules.IsLogonThrottled(callback.Result))
        {
            OnLogonThrottled(callback.Result);
            return; // DisconnectedCallback follows and waits the throttle out
        }

        if (callback.Result != EResult.OK)
        {
            LastError = $"Logon failed: {callback.Result}";
            _events.Add(_account.Username, "error", $"Logon failed: {callback.Result}");
            NotifyEvent(
                "Logon failed",
                SessionRules.IsTokenRejected(callback.Result)
                    ? "Steam refused the stored login. Re-link this account with a QR code."
                    : "Steam refused the logon.",
                DiscordNotifier.Red,
                fields: [("Reason", PresenceEmbeds.Humanize(callback.Result.ToString()))]);
            _logger.Error(
                "Logon failed: {Result} / {ExtendedResult}",
                callback.Result,
                callback.ExtendedResult);

            if (SessionRules.IsTokenRejected(callback.Result))
            {
                _logger.Warning("Stored token rejected — deleting it; re-link the account with a QR code");
                _tokenStore.Delete();
                _stopping = true;
            }

            return; // DisconnectedCallback follows and decides retry vs exit
        }

        _logonWatchdog.Stop();
        LastError = null;
        _sessionConflict = false;
        _playingElsewhere = false;
        _reconnectAttempts = 0; // healthy logon resets the backoff
        _logger.Information("Logged on");
        _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterAuths);
        _lastLogonAt = DateTimeOffset.UtcNow;
        SteamId64 = _client.SteamID?.ConvertToUInt64();
        FetchSteamPlaytimeAsync().LogFailure(_logger, "Steam playtime fetch failed");
        RefreshAchievementsAsync().LogFailure(_logger, "Achievement refresh failed");
        ReadFamilyViewAsync(callback.ParentalSettings).LogFailure(_logger, "Family View read failed");
        ReadAccountChecksAsync().LogFailure(_logger, "Account checks read failed");
        RefreshProfile();

        // Honour a manual pause across reconnects: don't re-announce.
        if (_manualPaused)
        {
            _announcer.ClearPresence(_client, _friends);
            Status = WorkerStatus.Paused;
            return;
        }

        // Defer announcing so Steam can tell us if the account is already
        // playing for real — then we yield instead of stealing the session.
        Status = WorkerStatus.Connecting;
        AnnounceWhenClearAsync().LogFailure(_logger, "Announce after logon failed");
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task AnnounceWhenClearAsync()
    {
        DateTimeOffset logon = _lastLogonAt;
        await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);

        if (_lastLogonAt != logon || _manualPaused || _stopping || _client.SteamID is null)
        {
            return;
        }

        if (_playingElsewhere)
        {
            _announcer.ClearPresence(_client, _friends);
            Status = WorkerStatus.PlayingElsewhere;
            _events.Add(_account.Username, "info", "Playing for real elsewhere — staying paused");

            // A conflict episode is still open: watch for the real session to end,
            // so the recovery is logged whenever the presence comes back.
            if (_conflictEpisodeOpen)
            {
                ConfirmRecoveryAsync().LogFailure(_logger, "Recovery watch failed");
            }

            return;
        }

        _announcer.Announce(_client, _friends);
        Status = WorkerStatus.InGame;
        InGameSince = DateTimeOffset.UtcNow;

        if (!_conflictEpisodeOpen)
        {
            // During a conflict episode the kick/relogon cycle would flood the log.
            _events.Add(_account.Username, "success", "Connected and shown in-game");
        }

        WatchRecoveryInConflict();
    }

    /// <summary>
    /// Every return to the in-game state funnels here: during an open conflict
    /// episode it starts the recovery watcher that closes the episode.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void WatchRecoveryInConflict()
    {
        if (_conflictEpisodeOpen)
        {
            ConfirmRecoveryAsync().LogFailure(_logger, "Recovery watch failed");
        }
    }

    public uint AppId => _account.AppId;

    public bool IsManuallyPaused => _manualPaused;

    /// <summary>
    /// Applies edited settings to the live session. The announced games are
    /// swapped in place — the running session keeps its logon, so changing the
    /// emulated game costs no logoff/relogon (and no fresh Steam authentication).
    /// Playtime collected so far is credited to the games announced until now.
    /// Returns false when nothing is left to announce and the worker shut down.
    /// </summary>
    public bool ApplyAccountUpdate(AccountRecord updated)
    {
        lock (_appsGate)
        {
            bool titleChanged = updated.CustomGameTitle != _account.CustomGameTitle;
            bool statusChanged = updated.OnlineStatus != _account.OnlineStatus;
            bool resend = titleChanged || statusChanged;

            if (statusChanged)
            {
                _events.Add(_account.Username, "info", $"Online status set to {PresenceEmbeds.Humanize(updated.OnlineStatus.ToString())}");
            }

            _account = updated;
            _announcer.SetRichPresence(updated.RichPresence);
            _announcer.SetCustomTitle(updated.CustomGameTitle);
            _announcer.SetOnlineStatus(updated.OnlineStatus);

            FarmToggle toggle = _farmer.Follow(updated.FarmCards, _runToken);

            if (toggle.TurnedOff)
            {
                _events.Add(_account.Username, "muted", "Card farming turned off");
            }

            if (toggle.OwnsAnnouncedSet)
            {
                // Card farming owns the announced set; only a new title or status is re-sent.
                if (titleChanged)
                {
                    _farmer.FitTitle();
                }

                if (resend && Status == WorkerStatus.InGame)
                {
                    _announcer.Announce(_client, _friends);
                }

                return true;
            }

            List<uint> apps = PlaytimeGoals.ConfiguredApps(updated, _statsStore);

            // Card farming picks its games at its next badges read.
            bool farmingPending = updated.FarmCards && !_farmer.IsDone;

            // Nothing announced before or after still falls through: unless card
            // farming is about to fill it, that session has nothing to show and must stop.
            if ((apps.Count > 0 || farmingPending) && apps.SequenceEqual(_activeApps))
            {
                // Same games: only a new custom title or status is re-sent in
                // place; a paused session picks it up on its next announce.
                if (resend && Status == WorkerStatus.InGame)
                {
                    _announcer.Announce(_client, _friends);
                }

                return true;
            }

            // Whatever is banked so far belongs to the games announced until now.
            CommitSession();

            _activeApps.Clear();
            _activeApps.AddRange(apps);
            _announcer.SetApps(_activeApps);

            // Achievements and Steam's own playtime track the primary app, which
            // may have just changed — drop them instead of showing the old game's.
            Achievements = [];
            AchievementsUpdatedAt = null;
            _unlocks.Reset();
            SteamPlaytimeMinutes = null;

            if (apps.Count == 0 && farmingPending)
            {
                _logger.Information("No configured game left — waiting for card farming");

                if (_client.SteamID is not null && Status == WorkerStatus.InGame)
                {
                    _announcer.Announce(_client, _friends);
                }

                return true;
            }

            if (apps.Count == 0)
            {
                _logger.Information("No game left to announce — stopping worker");
                _events.Add(_account.Username, "muted", "Game removed — presence stopped");

                if (_client.SteamID is not null)
                {
                    _announcer.ClearPresence(_client, _friends);
                }

                Status = WorkerStatus.Stopped;
                _stopping = true;
                _user.LogOff();
                _client.Disconnect();
                return false;
            }

            _logger.Information("Announced games swapped live to {AppIds}", _activeApps);
            _events.Add(
                _account.Username,
                "info",
                $"Now emulating {NameOf(updated.AppId)}");

            if (_client.SteamID is not null && !_stopping && !_manualPaused && !_playingElsewhere)
            {
                _announcer.Announce(_client, _friends);
                Status = WorkerStatus.InGame;
                InGameSince = DateTimeOffset.UtcNow;

                RefreshAchievementsAsync().LogFailure(_logger, "Achievement refresh failed");
                FetchSteamPlaytimeAsync().LogFailure(_logger, "Steam playtime fetch failed");
            }

            return true;
        }
    }

    /// <summary>
    /// Manually releases the in-game session (so the real client can launch the
    /// game without the "logged in elsewhere" dialog) or resumes it.
    /// </summary>
    public void SetManualPause(bool paused)
    {
        if (paused)
        {
            if (!_manualPaused)
            {
                _manualPaused = true;
                CommitSession();

                if (_client.SteamID is not null)
                {
                    _announcer.ClearPresence(_client, _friends);
                }

                Status = WorkerStatus.Paused;
                _events.Add(_account.Username, "muted", "Paused manually");
            }
        }
        else if (_manualPaused)
        {
            _manualPaused = false;

            if (_client.SteamID is not null)
            {
                _announcer.Announce(_client, _friends);
                Status = WorkerStatus.InGame;
                InGameSince = DateTimeOffset.UtcNow;
            }

            _events.Add(_account.Username, "success", "Resumed manually");
        }
    }

    private long EmulatedMinutesTotal()
    {
        long seconds = _statsStore.GetSeconds(_account.Username, _account.AppId);

        if (InGameSince is { } start)
        {
            seconds += (long)(DateTimeOffset.UtcNow - start).TotalSeconds;
        }

        return seconds / 60;
    }

    /// <summary>
    /// Sends a Discord embed about this player, styled like a Steam profile
    /// card: the author line shows the avatar (default Steam avatar until
    /// known) and links to the profile, the title optionally to a store page.
    /// </summary>
    private void NotifyEvent(
        string title,
        string description,
        uint color,
        string? imageUrl = null,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null) =>
        Notify(Card.Embed(title, description, color, imageUrl, fields, titleUrl));

    private void Notify(DiscordNotifier.Embed embed) =>
        _notifier.NotifyBatch([embed with { Username = _account.Username }]);

    /// <summary>Display name of one of the announced apps, app id as the fallback.</summary>
    public string NameOf(uint appId) =>
        (appId == _account.AppId ? _account.GameName : null)
        ?? _gameNames.GetName(appId)
        ?? $"App {appId}";

    private List<(string Name, string Value)> StatsFields() =>
        PresenceEmbeds.StatsFields(new PlaytimeSummary(
            EmulatedMinutesTotal(),
            SteamPlaytimeMinutes,
            _account.GoalFor(_account.AppId)));

    /// <summary>
    /// Pauses/resumes the presence to mimic human habits: a nightly sleep
    /// window plus two short daytime breaks, deterministic per account+day.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task HumanizeLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);

                DateTimeOffset now = DateTimeOffset.UtcNow;
                // Manual pause wins: keep it paused, never auto-resume under it.
                bool shouldPause = _manualPaused || BehaviorSchedule.IsInBreak(_account, now);

                if (shouldPause && Status == WorkerStatus.InGame)
                {
                    _logger.Information("Humanized break starting");
                    CommitSession();
                    _announcer.ClearPresence(_client, _friends);
                    Status = WorkerStatus.Paused;
                    _events.Add(_account.Username, "muted", "Paused (human break)");
                }
                else if (!shouldPause && Status == WorkerStatus.Paused)
                {
                    _logger.Information("Humanized break over, announcing again");
                    _announcer.Announce(_client, _friends);
                    Status = WorkerStatus.InGame;
                    InGameSince = DateTimeOffset.UtcNow;
                    _events.Add(_account.Username, "success", "Break over — back in-game");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>
    /// Occasionally shifts the online state (Online → Away → Snooze) while in-game,
    /// on an independent per-account timer, so presence looks like a real player
    /// idling rather than a bot that is always "Online".
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task PersonaVariationLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(RandomNumberGenerator.GetInt32(20, 75)), cancellationToken).ConfigureAwait(false);

                // A pinned online status never varies.
                if (Status != WorkerStatus.InGame || _manualPaused || _client.SteamID is null
                    || _account.OnlineStatus != OnlineStatus.Auto)
                {
                    continue;
                }

                EPersonaState state = SessionRules.PersonaForRoll(RandomNumberGenerator.GetInt32(100));

                _friends.SetPersonaState(state);
                _logger.Debug("Persona micro-variation: {State}", state);
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>
    /// Commits the in-flight session to disk every 5 minutes, so a hard crash
    /// or power loss costs at most 5 minutes of stats instead of the whole session.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task FlushStatsLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);

                if (InGameSince is { } start)
                {
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    InGameSince = now;
                    CreditSeconds((long)(now - start).TotalSeconds);
                }

                // Refresh persona name + avatar once a day.
                if (Status is WorkerStatus.InGame or WorkerStatus.Paused or WorkerStatus.PlayingElsewhere
                    && DateTimeOffset.UtcNow - _lastProfileRefresh > TimeSpan.FromHours(24))
                {
                    RefreshProfile();
                }

                await RenewTokenIfDueAsync().ConfigureAwait(false);
                CheckTokenExpiry();

                if (CheckGoals())
                {
                    return; // nothing left to farm, the worker is shutting down
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>
    /// Mints an access token once a day with renewal allowed, so Steam can hand
    /// out a fresh refresh token before the stored one expires (saved by
    /// <see cref="MintWebLoginAsync"/>) even when no web session is ever opened.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task RenewTokenIfDueAsync()
    {
        if (DateTimeOffset.UtcNow - _lastTokenRenewal < TokenRenewalInterval)
        {
            return;
        }

        _lastTokenRenewal = DateTimeOffset.UtcNow;
        await MintWebLoginAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Warns on Discord (once) when the stored refresh token expires within 7 days.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void CheckTokenExpiry()
    {
        if (_tokenExpiry.Check(DateTimeOffset.UtcNow, _tokenStore.Load) is not { } warning)
        {
            return;
        }

        _logger.Warning("Refresh token expires {Expiry} ({Days:0.#} days)", warning.Expiry, warning.Remaining.TotalDays);
        _events.Add(
            _account.Username,
            "warning",
            $"Refresh token expires in {Math.Max(0, warning.Remaining.TotalDays):0.#} day(s)");
        NotifyEvent(
            "Login expires soon",
            TokenExpiryCheck.Action,
            DiscordNotifier.Orange,
            fields: [("Expires", $"<t:{warning.Expiry.ToUnixTimeSeconds()}:R>")]);
    }

    private void CommitSession()
    {
        if (InGameSince is { } start)
        {
            InGameSince = null;
            CreditSeconds((long)(DateTimeOffset.UtcNow - start).TotalSeconds);
        }
    }

    /// <summary>
    /// Credits emulated seconds to every announced app. Steam counts the time
    /// on all games announced at once, so the per-game goals must too.
    /// </summary>
    private void CreditSeconds(long seconds)
    {
        uint[] apps;

        lock (_appsGate)
        {
            // Family-held apps are hidden from Steam, so they are not idled.
            apps = _announcer.Unheld(_activeApps);
        }

        foreach (uint appId in apps)
        {
            _statsStore.AddSeconds(_account.Username, appId, seconds);
        }
    }

    /// <summary>
    /// Drops every app that reached its goal from the announced set — it stops
    /// collecting playtime there and then — and shuts the worker down once
    /// nothing is left to farm. True when the worker is stopping.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private bool CheckGoals()
    {
        if (_farmer.FarmApps is not null)
        {
            return false; // card farming decides the announced set while it runs
        }

        List<uint> reached;

        lock (_appsGate)
        {
            reached = _activeApps.Where(appId => PlaytimeGoals.IsReached(_account, _statsStore, appId)).ToList();
        }

        if (reached.Count == 0)
        {
            return false;
        }

        foreach (uint appId in reached)
        {
            lock (_appsGate)
            {
                _activeApps.Remove(appId);
            }

            double goal = _account.GoalFor(appId);

            _logger.Information(
                "Goal of {Goal} h reached on app {AppId} — no longer announced", goal, appId);
            _events.Add(
                _account.Username,
                "success",
                $"Goal of {goal:0.#} h reached on {NameOf(appId)}");
            NotifyEvent(
                $"{PlaytimeGoals.ReachedTitle} · {NameOf(appId)}",
                $"**{goal:0.#} h** emulated. The game is no longer announced.",
                DiscordNotifier.Green,
                PresenceEmbeds.HeaderUrlOf(appId),
                StatsFields(),
                titleUrl: PresenceEmbeds.StoreUrlOf(appId));
        }

        if (_activeApps.Count == 0)
        {
            _events.Add(_account.Username, "success", "All goals reached — stopped");
            NotifyEvent(
                "All goals reached",
                "Nothing left to farm, so this account stopped.",
                DiscordNotifier.Green,
                fields: StatsFields());
            _stopping = true;
            _user.LogOff();
            _client.Disconnect();
            return true;
        }

        _announcer.SetApps(_activeApps);

        if (Status == WorkerStatus.InGame)
        {
            _announcer.Announce(_client, _friends);
        }

        return false;
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task FetchSteamPlaytimeAsync()
    {
        try
        {
            SteamUnifiedMessages unified = _client.GetHandler<SteamUnifiedMessages>()!;
            Player playerService = unified.CreateService<Player>();

            CPlayer_GetOwnedGames_Request request = new()
            {
                steamid = _client.SteamID?.ConvertToUInt64() ?? 0,
                include_played_free_games = true,
                include_appinfo = false,
            };
            request.appids_filter.Add(_account.AppId);

            SteamUnifiedMessages.ServiceMethodResponse<CPlayer_GetOwnedGames_Response> response = await playerService.GetOwnedGames(request);

            if (response.Result == EResult.OK)
            {
                CPlayer_GetOwnedGames_Response.Game? game = response.Body.games
                    .FirstOrDefault(owned => owned.appid == (int)_account.AppId);
                SteamPlaytimeMinutes = game?.playtime_forever ?? 0;
            }
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Debug(exception, "Could not fetch Steam playtime");
        }
    }

    /// <summary>
    /// Every app the account owns, free subscriptions and never-played
    /// free-to-play titles included. Null when the session cannot tell.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task<IReadOnlySet<uint>?> ReadOwnedAppsAsync()
    {
        if (_client.SteamID is not { } steamId || _client.GetHandler<SteamUnifiedMessages>() is not { } unified)
        {
            return null;
        }

        CPlayer_GetOwnedGames_Request request = new()
        {
            steamid = steamId.ConvertToUInt64(),
            include_appinfo = false,
            include_played_free_games = true,
            include_free_sub = true,
        };

        try
        {
            SteamUnifiedMessages.ServiceMethodResponse<CPlayer_GetOwnedGames_Response> response =
                await unified.CreateService<Player>().GetOwnedGames(request);

            if (response.Result != EResult.OK)
            {
                _logger.Warning("Owned games read failed: {Result}", response.Result);
                return null;
            }

            return response.Body.games.Select(game => (uint)game.appid).ToHashSet();
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Warning(exception, "Could not read the owned games");
            return null;
        }
    }

    /// <summary>
    /// Which of <paramref name="appIds"/> this account owns, by app or by the
    /// free package of <paramref name="freePackages"/> that grants it. Null
    /// when the library could not be read.
    /// </summary>
    public Task<IReadOnlyList<uint>?> OwnedAmongAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages) =>
        _library.KnownOwnedAmongAsync(appIds, freePackages);

    /// <summary>
    /// Re-reads the achievements every 2 minutes while the session is live, so
    /// anything unlocked in the real game shows up on the profile on its own.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task AchievementLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);

                if (_client.SteamID is not null)
                {
                    await RefreshAchievementsAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>
    /// Pulls the achievement schema and unlock bits over the live session (no
    /// Web API key, works on private profiles), then merges in the global
    /// unlock rates and orders the list easiest first.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task RefreshAchievementsAsync()
    {
        if (_account.AppId == 0 || _client.SteamID is not { } steamId)
        {
            return;
        }

        CMsgClientGetUserStatsResponse? response = await _userStats.GetUserStatsAsync(
            _account.AppId, steamId, TimeSpan.FromSeconds(20), CancellationToken.None).ConfigureAwait(false);

        if (response is null)
        {
            _logger.Warning(
                "No user stats response for app {AppId} — achievements stay empty",
                _account.AppId);
            return;
        }

        IReadOnlyList<AchievementInfo> parsed = AchievementSchema.Parse(response, _logger);

        if (parsed.Count == 0)
        {
            // Game without achievements, or not owned by this account.
            Achievements = [];
            AchievementsUpdatedAt = DateTimeOffset.UtcNow;
            return;
        }

        IReadOnlyDictionary<string, double> rates =
            await _achievementRates.GetAsync(_account.AppId, CancellationToken.None).ConfigureAwait(false);

        Achievements = parsed
            .Select(achievement => rates.TryGetValue(achievement.ApiName, out double percent)
                ? achievement with { GlobalPercent = percent }
                : achievement)
            // Easiest first: the more owners hold it, the easier it is.
            // Rate-less achievements sort last rather than pretending to be hard.
            .OrderByDescending(achievement => achievement.GlobalPercent ?? -1)
            .ThenBy(achievement => achievement.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        AchievementsUpdatedAt = DateTimeOffset.UtcNow;
        NotifyNewUnlocks(Achievements);
    }

    /// <summary>Announces the achievements unlocked since the previous refresh.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void NotifyNewUnlocks(IReadOnlyList<AchievementInfo> achievements)
    {
        UnlockReport report = _unlocks.Update(achievements);

        if (report.Fresh.Count == 0)
        {
            return;
        }

        foreach (AchievementInfo achievement in report.Fresh)
        {
            _logger.Information("Achievement unlocked: {Name}", achievement.Name);
            _events.Add(
                _account.Username,
                "success",
                $"Achievement unlocked — {achievement.Name}");
        }

        _notifier.NotifyBatch([
            .. PresenceEmbeds.Unlocks(report, Card, _account.AppId, NameOf(_account.AppId))
                .Select(embed => embed with { Username = _account.Username }),
        ]);
    }

    /// <summary>
    /// Asks Steam to grant the free-on-demand licenses of the given apps — the
    /// same thing the store's "Play game" button does for a free-to-play title.
    /// Nothing is enumerated: only these ids are requested, and Steam answers
    /// which ones it granted. A free-to-keep promotion the session refuses is
    /// claimed on the store when <paramref name="freePackages"/> names its free
    /// package. Apps that aren't free simply come back ungranted. Apps already
    /// in the library are skipped, and a grant counts only once the library
    /// shows it.
    /// </summary>
    public async Task<FreeLicenseResult> RequestFreeLicensesAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null)
    {
        if (appIds.Count == 0)
        {
            return new FreeLicenseResult(false, [], "No app requested");
        }

        if (_client.SteamID is null)
        {
            return new FreeLicenseResult(false, [], "Account is not logged on");
        }

        return await ClaimFreeLicensesAsync(appIds, freePackages).ConfigureAwait(false);
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task<FreeLicenseResult> ClaimFreeLicensesAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages)
    {
        LicenseClaimReport report = await _licenseClaimer.ClaimAsync(appIds, freePackages).ConfigureAwait(false);
        ReportClaim(report);
        return FreeLicenseOutcome.Result(report, NameOf);
    }

    /// <summary>
    /// Discord and the activity log hear about the apps that landed and about
    /// each failing app once; apps already owned stay quiet.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void ReportClaim(LicenseClaimReport report)
    {
        if (report.Added.Count > 0)
        {
            _logger.Information(
                "Free licenses added for apps {AppIds} (packages {Packages})",
                report.Added,
                report.Packages);
            _events.Add(
                _account.Username,
                "success",
                $"Free license added — {string.Join(", ", report.Added.Select(NameOf))}");
            Notify(PresenceEmbeds.LicensesAdded(Card, report.Added, NameOf));
        }

        IReadOnlyDictionary<uint, string> failures = ClaimFailures.Fresh(report);

        if (failures.Count == 0)
        {
            return;
        }

        List<string> lines = [.. failures.Select(failure => $"{NameOf(failure.Key)} — {failure.Value}")];
        _logger.Warning("Free licenses not added: {Failures}", lines);
        _events.Add(_account.Username, "warning", $"Free license not added — {string.Join("; ", lines)}");
        Notify(PresenceEmbeds.LicensesNotAdded(Card, failures, NameOf));
    }

    /// <summary>
    /// One app: the client session first — it grants free-on-demand apps — then,
    /// for a promotion it refuses, the store with the free package. The failure
    /// is null when Steam granted it.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task<(IReadOnlyList<uint> Packages, string? Failure)> ClaimOneAsync(uint appId, uint? packageId)
    {
        string failure;

        try
        {
            SteamApps steamApps = _client.GetHandler<SteamApps>()!;
            SteamApps.FreeLicenseCallback callback = await steamApps.RequestFreeLicense([appId]);

            // A free-on-demand app is granted as the *package* that carries
            // it, and Steam then leaves granted_appids empty. Counting only
            // GrantedApps reported every successful claim as "granted
            // nothing — not free (or already owned)".
            if (callback.GrantedApps.Count > 0 || callback.GrantedPackages.Count > 0)
            {
                return (callback.GrantedPackages.ToList(), null);
            }

            string? country = callback.Result == EResult.RegionLocked ? await _store.GetCountryAsync().ConfigureAwait(false) : null;
            failure = FreeLicenseOutcome.Describe(callback.Result, country);
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Warning(exception, "Free license request failed for {AppId}", appId);
            failure = exception.Message;
        }

        if (packageId is not { } package)
        {
            return ([], failure);
        }

        string? storeFailure = await _storeClaimer.ClaimAsync(package).ConfigureAwait(false);
        return storeFailure is null ? ([package], null) : ([], storeFailure);
    }

    /// <summary>
    /// Closes a conflict episode: waits for the presence to hold in-game for 90
    /// uninterrupted seconds, then logs the recovery once. A human break or
    /// a real play session in between only postpones the confirmation — it never
    /// cancels it, which used to leave the account silent for good. Gives up only
    /// when the account is kicked again (a new logon starts a fresh watcher).
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task ConfirmRecoveryAsync()
    {
        if (_recoveryPending)
        {
            return; // one watcher per conflict episode
        }

        _recoveryPending = true;

        try
        {
            DateTimeOffset loggedOnAt = _lastLogonAt;
            DateTimeOffset? inGameSince = null;

            while (_running && !_stopping && _conflictEpisodeOpen && _lastLogonAt == loggedOnAt)
            {
                await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);

                if (Status != WorkerStatus.InGame)
                {
                    inGameSince = null; // paused / playing elsewhere: wait it out
                    continue;
                }

                inGameSince ??= DateTimeOffset.UtcNow;

                if (!SessionRules.IsRecoveryStable(inGameSince.Value, DateTimeOffset.UtcNow))
                {
                    continue;
                }

                _conflictEpisodeOpen = false;
                _events.Add(_account.Username, "success", "Reconnected — session stable");
                return;
            }
        }
        finally
        {
            _recoveryPending = false;
        }
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnAccountInfo(SteamUser.AccountInfoCallback callback)
    {
        PersonaName = callback.PersonaName;
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void RefreshProfile()
    {
        _lastProfileRefresh = DateTimeOffset.UtcNow;

        if (_client.SteamID is { } steamId)
        {
            _friends.RequestFriendInfo(
                steamId,
                EClientPersonaStateFlag.PlayerName | EClientPersonaStateFlag.Presence);
        }
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnPersonaState(SteamFriends.PersonaStateCallback callback)
    {
        if (callback.FriendID != _client.SteamID)
        {
            return;
        }

        if (!string.IsNullOrEmpty(callback.Name))
        {
            PersonaName = callback.Name;
        }

        PersonaState = callback.State.ToString();

        if (callback.AvatarHash is { Length: > 0 } hash && hash.Any(value => value != 0))
        {
            AvatarHash = Convert.ToHexString(hash).ToLowerInvariant();
        }
    }

    /// <summary>
    /// Auto-pause while the real Steam client is playing on this account,
    /// and resume once it stops — no more session tug-of-war.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnPlayingSessionState(SteamUser.PlayingSessionStateCallback callback)
    {
        _playingElsewhere = callback.PlayingBlocked;

        if (_manualPaused)
        {
            return; // manual pause takes precedence
        }

        if (callback.PlayingBlocked)
        {
            // The real client is (or just started) playing this game. Yield so we
            // never steal the session back and interrupt the actual game.
            if (Status is WorkerStatus.InGame or WorkerStatus.Connecting)
            {
                _logger.Information("Account is playing for real elsewhere — pausing emulation");
                _events.Add(_account.Username, "info", "Playing for real elsewhere — emulation paused");
                CommitSession();
                _announcer.ClearPresence(_client, _friends);
                Status = WorkerStatus.PlayingElsewhere;
            }
        }
        else if (Status == WorkerStatus.PlayingElsewhere)
        {
            _logger.Information("Real game session ended — resuming emulation");
            _events.Add(_account.Username, "success", "Real game ended — emulation resumed");
            _announcer.Announce(_client, _friends);
            Status = WorkerStatus.InGame;
            InGameSince = DateTimeOffset.UtcNow;
            WatchRecoveryInConflict();
        }
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnLoggedOff(SteamUser.LoggedOffCallback callback)
    {
        _logger.Warning("Logged off: {Result}", callback.Result);

        _sessionConflict = SessionRules.IsSessionConflict(callback.Result);
        LastError = SessionRules.LoggedOffError(callback.Result);

        if (_sessionConflict)
        {
            _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterSessionConflicts);

            // One activity entry per conflict episode: a 15+ minute stable
            // session in between counts as a new episode.
            if (SessionRules.StartsNewConflictEpisode(_lastLogonAt, DateTimeOffset.UtcNow))
            {
                _conflictEpisodeOpen = false;
            }

            if (!_conflictEpisodeOpen)
            {
                _conflictEpisodeOpen = true;
                _events.Add(_account.Username, "warning", "Account in use elsewhere — backing off");
            }
        }
        else if (callback.Result != EResult.OK)
        {
            NotifyEvent(
                "Logged off",
                "Steam ended the session.",
                DiscordNotifier.Orange,
                fields: [("Reason", PresenceEmbeds.Humanize(callback.Result.ToString()))]);
        }
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnDisconnected(SteamClient.DisconnectedCallback callback) =>
        ReconnectAfterDisconnectAsync(callback).LogFailure(_logger, "Reconnect after disconnect failed");

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task ReconnectAfterDisconnectAsync(SteamClient.DisconnectedCallback callback)
    {
        _logonWatchdog.Stop();
        CommitSession();
        PersonaState = null; // stale until the next connection reports it
        _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterDisconnects);

        bool logonOverdue = _logonOverdue;
        _logonOverdue = false;

        if (SessionRules.EndsSession(callback.UserInitiated, _stopping, _logOnAgain || logonOverdue))
        {
            _running = false;
            return;
        }

        if (_logOnAgain)
        {
            _logOnAgain = false;
            Status = WorkerStatus.Connecting;
            _logger.Information("Logging on again with the renewed refresh token");
            _client.Connect();
            return;
        }

        if (_sessionConflict)
        {
            Status = WorkerStatus.InUseElsewhere;
        }
        else
        {
            // Transient failure (Steam down, logons limited, CM dropped).
            _reconnectAttempts++;
            Status = WorkerStatus.Connecting;
        }

        ReconnectReason reason = _sessionConflict ? ReconnectReason.SessionConflict
            : _logonThrottled ? ReconnectReason.LogonThrottled
            : ReconnectReason.Transient;
        _logonThrottled = false; // the next refusal sets it again

        // Jitter so many accounts don't reconnect in lockstep (and look less botty).
        TimeSpan delay = SessionRules.ReconnectDelay(_reconnectDelay, reason, _reconnectAttempts)
            + TimeSpan.FromMilliseconds(
                RandomNumberGenerator.GetInt32(0, (int)SessionRules.MaxJitter(reason).TotalMilliseconds));

        _logger.Warning(
            "Disconnected, reconnecting in {Delay} (attempt {Attempt})", delay, _reconnectAttempts);
        await Task.Delay(delay).ConfigureAwait(false);
        _client.Connect();
    }

    /// <summary>What the CM session reports about the account's standing; fields stay null until Steam sends them.</summary>
    public AccountHealth Health { get; private set; } = new();

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnWalletInfo(SteamUser.WalletInfoCallback callback) =>
        UpdateHealth(Health with
        {
            WalletCents = callback.LongBalance,
            WalletCurrency = callback.HasWallet ? callback.Currency.ToString() : null,
        });

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnVacStatus(SteamApps.VACStatusCallback callback) =>
        UpdateHealth(Health with { VacBannedApps = callback.BannedApps.Order().ToList() });

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnLimitedAccount(LimitedAccountHandler.LimitedAccountCallback callback) =>
        UpdateHealth(Health with { IsLimited = callback.IsLimited });

    /// <summary>
    /// Stores the new reading and alerts once on a change that matters. The
    /// reading survives reconnects, so a ban that lands mid-run is caught;
    /// a restart starts from a fresh baseline.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void UpdateHealth(AccountHealth current)
    {
        HealthAlerts alerts = HealthChanges.Detect(Health, current);
        Health = current;

        if (alerts.NewVacBans.Count > 0)
        {
            string games = PresenceEmbeds.JoinNames([.. alerts.NewVacBans.Select(appId => PresenceEmbeds.StoreLink(appId, NameOf(appId)))]);
            _logger.Warning("New VAC ban on apps {AppIds}", alerts.NewVacBans);
            _events.Add(_account.Username, "error", $"New VAC ban — {string.Join(", ", alerts.NewVacBans.Select(NameOf))}");
            NotifyEvent(
                alerts.NewVacBans.Count == 1 ? "New VAC ban" : $"{alerts.NewVacBans.Count} new VAC bans",
                $"Steam reports a VAC ban on {games}.",
                DiscordNotifier.Red,
                fields: [("Total bans", $"**{current.VacBannedApps?.Count ?? 0}**")]);
        }

        if (alerts.BecameLimited)
        {
            _logger.Warning("Account became limited");
            _events.Add(_account.Username, "warning", "Account became limited");
            NotifyEvent("Account limited", "Steam now reports this account as limited.", DiscordNotifier.Orange);
        }

        if (alerts.FamilyViewOn)
        {
            _events.Add(_account.Username, "warning", "Family View is on — some games may be blocked");
        }
    }

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnEmailAddressInfo(SteamUser.EmailAddrInfoCallback callback) =>
        UpdateHealth(Health with { EmailVerified = callback.IsValidated });

    /// <summary>Steam's answer to a profile rename asked from the account page.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnPersonaChange(SteamFriends.PersonaChangeCallback callback)
    {
        if (callback.Result != EResult.OK)
        {
            _events.Add(_account.Username, "error", $"Steam refused the new profile name ({PresenceEmbeds.Humanize(callback.Result.ToString())})");
            return;
        }

        PersonaName = callback.Name;
    }

    /// <summary>
    /// The checklist's Steam Guard, phone and level, read once per logon: Steam
    /// Guard details first, the authenticator status only when they are missing.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task ReadAccountChecksAsync()
    {
        CCredentials_GetSteamGuardDetails_Response? details = await _live.GetSteamGuardDetailsAsync().ConfigureAwait(false);
        string steamGuard = details is not null
            ? AccountSecurity.SteamGuardOf(details)
            : AccountSecurity.SteamGuardOf(await _live.GetTwoFactorStatusAsync().ConfigureAwait(false));
        uint? level = await _live.GetSteamLevelAsync().ConfigureAwait(false);

        UpdateHealth(Health with
        {
            SteamGuard = steamGuard,
            PhoneVerified = details?.is_phone_verified ?? Health.PhoneVerified,
            SteamLevel = level ?? Health.SteamLevel,
        });
    }

    /// <summary>Family View from the logon's parental settings, else asked from Steam.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task ReadFamilyViewAsync(ParentalSettings? fromLogon)
    {
        bool? familyView = fromLogon?.is_enabled
            ?? HealthChanges.FamilyViewOf(await _live.GetParentalSettingsAsync().ConfigureAwait(false));

        UpdateHealth(Health with { FamilyView = familyView ?? Health.FamilyView });
    }

    #region Account insights

    private readonly LiveSteamAccount _live;

    /// <summary>Steam calls for the security, Points Shop, inventory and family views; null until logged on.</summary>
    public ILiveAccount? Live => _client.IsConnected && _client.SteamID is not null && SteamId64 is not null ? _live : null;

    public string Username => _account.Username;

    /// <summary>The announced game and the extra ones.</summary>
    public IReadOnlyList<uint> IdledAppIds => [_account.AppId, .. _account.ExtraAppIds];

    public void AddEvent(string level, string message) => _events.Add(_account.Username, level, message);

    public void Notify(
        string title,
        string description,
        uint color,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null) =>
        NotifyEvent(title, description, color, fields: fields, titleUrl: titleUrl);

    #endregion

    #region Steam progress

    private readonly LiveProgressAccount _progress;

    /// <summary>Level, family watch, discovery queue, privacy and player counts; null until logged on.</summary>
    public IProgressAccount? Progress => Live is null ? null : _progress;

    /// <summary>The card farmer's last badges read while card farming is on; the reader checks its age.</summary>
    public BadgeSnapshot? FarmerBadges => _account.FarmCards ? _farmer.Badges : null;

    public IReadOnlySet<uint> HeldFamilyApps => _announcer.Held;

    /// <summary>Stops announcing borrowed apps a family member is playing; an empty set resumes them.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    public void HoldFamilyApps(IReadOnlySet<uint> appIds)
    {
        // Time banked so far belongs to the apps announced until now.
        bool inGame = InGameSince is not null;
        CommitSession();

        lock (_appsGate)
        {
            _announcer.Hold(appIds);
        }

        if (inGame)
        {
            InGameSince = DateTimeOffset.UtcNow;
        }

        if (_client.SteamID is not null && Status == WorkerStatus.InGame)
        {
            _announcer.Announce(_client, _friends);
        }
    }

    #endregion

    #region Account activity

    /// <summary>Keys, pending items, card-drop and message pings; null in a claim-only session.</summary>
    private readonly AccountActivity? _activity;
    private readonly RecentPurchases _purchases;

    /// <summary>Null until logged on, like <see cref="Live"/>.</summary>
    public IAccountActivity? Activity => Live is null ? null : _activity;

    ILiveAccount IActivityHost.Account => _live;

    bool IActivityHost.IncludeMessageText => _account.IncludeMessageText;

    Task<IReadOnlyList<uint>> IActivityHost.RefreshCardDropsAsync() => _farmer.RefreshAfterNewItemsAsync(_runToken);

    #endregion

    #region Web session and store claims

    /// <summary>Store/community session of this account; its cookies stay in memory.</summary>
    private readonly SteamWebSession _web;

    private readonly StoreLicenseClaimer _storeClaimer;

    /// <summary>What the account owns, checked before and after every claim.</summary>
    private readonly AccountLibrary _library;

    private readonly VerifiedLicenseClaimer _licenseClaimer;

    private readonly LiveStoreSession _store;

    /// <summary>Store calls over this session; null until logged on.</summary>
    public IStoreSession? Store => _client.SteamID is not null ? _store : null;

    private bool _firstLicenseListSeen;

    /// <summary>
    /// Run once per start, when the first license list arrives: the session can
    /// claim licenses and knows what the account owns. Reconnects do not repeat it.
    /// </summary>
    public Func<Task>? FirstLogon { get; set; }

    /// <summary>Free-license failures already reported for this account; the manager shares one across restarts.</summary>
    public ReportedClaimFailures ClaimFailures { get; init; } = new();

    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private void OnLicenseList(SteamApps.LicenseListCallback callback)
    {
        if (callback.Result != EResult.OK)
        {
            return;
        }

        uint[] packages = [.. callback.LicenseList.Select(license => license.PackageID)];
        _storeClaimer.SetOwnedPackages(packages);
        _library.SetOwnedPackages(packages);

        PaidLicense[] paid = [.. callback.LicenseList
            .Where(license => RecentPurchases.IsPaid(license.PaymentMethod))
            .Select(license => new PaidLicense(license.PackageID, new DateTimeOffset(DateTime.SpecifyKind(license.TimeCreated, DateTimeKind.Utc))))];
        // Off the callback thread: the PICS request awaits a Steam job this thread completes.
        Task.Run(() => _purchases.UpdateAsync(paid, _store)).LogFailure(_logger, "Reading recent purchases failed");

        if (!_firstLicenseListSeen && FirstLogon is { } firstLogon)
        {
            _firstLicenseListSeen = true;
            // Off the callback thread: the handler awaits Steam jobs this thread completes.
            Task.Run(firstLogon).LogFailure(_logger, "First-logon task failed");
        }
    }

    /// <summary>
    /// <c>steamLoginSecure</c> value for the web session: an access token minted
    /// from the stored refresh token. Never logged.
    /// </summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    private async Task<string?> MintWebLoginAsync(CancellationToken cancellationToken)
    {
        if (_client.SteamID is not { } steamId || _tokenStore.Load() is not { } refreshToken)
        {
            return null;
        }

        try
        {
            // A claim-only session never writes the token: a re-link may be saving a new one meanwhile.
            SteamKit2.Authentication.AccessTokenGenerateResult result =
                await _client.Authentication.GenerateAccessTokenForAppAsync(steamId, refreshToken, allowRenewal: !_claimOnly).ConfigureAwait(false);

            // Steam renews a refresh token nearing its expiry: keep the new one,
            // so the account never needs a new QR scan. The session then logs on
            // again with it, or Steam would list Presence's new token as a stranger's.
            if (!string.IsNullOrEmpty(result.RefreshToken) && _tokenStore.Save(result.RefreshToken))
            {
                _events.Add(_account.Username, "success", "Refresh token renewed");
                _logOnAgain = true;
                _client.Disconnect();
            }

            return $"{steamId.ConvertToUInt64()}||{result.AccessToken}";
        }
        catch (Exception exception) when (exception
            is SteamKit2.Authentication.AuthenticationException or AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Warning("Could not open a Steam web session: {Error}", exception.GetType().Name);
            return null;
        }
    }

    #endregion

    #region Card farming

    private CancellationToken _runToken;

    private readonly CardFarmer _farmer;

    /// <summary>Games still dropping cards at the last badges read; null until read.</summary>
    public IReadOnlyList<CardDropGame>? CardDrops => _farmer.CardDrops;

    /// <summary>App id → end of its refund window, for games bought in the last 14 days.</summary>
    public IReadOnlyDictionary<uint, DateTimeOffset> RefundableUntil => _purchases.RefundableUntil;

    bool ICardFarmSession.KeepFarming => _account.FarmCards && _running;

    bool ICardFarmSession.CanReadBadges => _client.SteamID is not null && SteamId64 is not null && !_manualPaused;

    bool ICardFarmSession.HasCustomTitle => !string.IsNullOrEmpty(_account.CustomGameTitle);

    /// <summary>The page signed in as this account; a signed-out copy renews the session once.</summary>
    [ExcludeFromCodeCoverage(Justification = LiveSession)]
    async Task<string?> ICardFarmSession.ReadBadgePageAsync(int page, CancellationToken cancellationToken)
    {
        if (SteamId64 is not { } steamId)
        {
            return null;
        }

        Uri url = new(BadgePage.UrlFor(steamId, page));

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (await _web.GetAsync(url, cancellationToken).ConfigureAwait(false) is not { } response)
            {
                return null;
            }

            if (response.Status == System.Net.HttpStatusCode.OK && BadgePage.IsSignedInAs(response.Body, steamId))
            {
                return response.Body;
            }

            _web.Invalidate();
        }

        _logger.Warning("Badges page {Page} did not open signed in", page);
        return null;
    }

    void ICardFarmSession.SwapAnnouncedApps(IReadOnlyList<uint> apps)
    {
        lock (_appsGate)
        {
            // Whatever is banked so far belongs to the games announced until now.
            CommitSession();
            _activeApps.Clear();
            _activeApps.AddRange(apps);
            _announcer.SetApps(_activeApps);
        }
    }

    void ICardFarmSession.OnFarming(IReadOnlyList<uint> apps, bool started)
    {
        if (_client.SteamID is not null && Status == WorkerStatus.InGame)
        {
            _announcer.Announce(_client, _friends);
            InGameSince = DateTimeOffset.UtcNow;
        }

        int dropsLeft = CardDrops?.Sum(game => game.DropsRemaining) ?? 0;
        _logger.Information("Card farming {AppIds} ({Drops} drop(s) left)", apps, dropsLeft);
        _events.Add(_account.Username, "info", $"Card farming {apps.Count} game(s), {dropsLeft} drop(s) left");
    }

    /// <summary>No drop left: says so and hands the announced set back to the configured games.</summary>
    void ICardFarmSession.OnFarmingDone(bool wasFarming)
    {
        _logger.Information("No card drops remaining — card farming done");
        _events.Add(_account.Username, "success", "No card drops remaining — card farming done");

        if (wasFarming)
        {
            // Only the end of a run goes to Discord: a re-check that finds nothing
            // (after any account edit) would otherwise repeat it.
            NotifyEvent(
                "Card farming done",
                "No card drops left. Back to the configured games.",
                DiscordNotifier.Green,
                titleUrl: SteamId64 is { } steamId ? BadgePage.UrlFor(steamId, 1) : null);
        }

        if (wasFarming || _activeApps.Count == 0)
        {
            ApplyAccountUpdate(_account);
        }
    }

    #endregion
}
