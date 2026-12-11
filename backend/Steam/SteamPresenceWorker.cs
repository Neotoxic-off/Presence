using Presence.Accounts;
using Presence.Authentication;
using Presence.Notifications;
using Presence.Stats;
using Serilog;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// Owns one Steam client lifecycle for one account: connect, authenticate,
/// announce presence, and reconnect until cancellation. One instance per run.
/// </summary>
public sealed class SteamPresenceWorker : ICardFarmSession
{
    /// <summary>
    /// Live account settings. Swapped in place by <see cref="ApplyAccountUpdate"/>
    /// so a game change reaches the running session without a reconnect.
    /// </summary>
    private AccountRecord _account;

    private readonly TimeSpan _reconnectDelay;
    private readonly IRefreshTokenProvider _tokenProvider;
    private readonly ITokenStore _tokenStore;
    private readonly IGamePresenceAnnouncer _announcer;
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
    private readonly object _appsGate = new();

    /// <summary>Achievements already unlocked at the previous refresh; null until the first one.</summary>
    private HashSet<string>? _unlockedBaseline;

    private bool _running = true;
    private bool _stopping;
    private bool _sessionConflict;
    private DateTimeOffset _lastConnectNotification = DateTimeOffset.MinValue;
    private DateTimeOffset _lastLogonAt = DateTimeOffset.MinValue;
    private volatile bool _conflictNotified;
    private volatile bool _recoveryPending;
    private volatile bool _manualPaused;
    private volatile bool _playingElsewhere;
    private int _reconnectAttempts;

    public WorkerStatus Status { get; private set; } = WorkerStatus.Stopped;

    public string? LastError { get; private set; }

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

    private string AvatarUrl => SteamAvatars.UrlFor(AvatarHash);

    private DateTimeOffset _lastProfileRefresh = DateTimeOffset.MinValue;
    private DateTimeOffset? _humanBreakStartedAt;
    private DateTimeOffset _lastTokenExpiryCheck = DateTimeOffset.MinValue;
    private bool _tokenExpiryWarned;

    public SteamPresenceWorker(
        AccountRecord account,
        TimeSpan reconnectDelay,
        IRefreshTokenProvider tokenProvider,
        ITokenStore tokenStore,
        IGamePresenceAnnouncer announcer,
        PlaytimeStatsStore statsStore,
        DiscordNotifier notifier,
        GameNameResolver gameNames,
        EventLog events,
        AchievementRates achievementRates,
        ILogger logger)
    {
        _achievementRates = achievementRates;
        _statsStore = statsStore;
        _notifier = notifier;
        _gameNames = gameNames;
        _events = events;
        _account = account;
        _reconnectDelay = reconnectDelay;
        _tokenProvider = tokenProvider;
        _tokenStore = tokenStore;
        _announcer = announcer;
        _logger = logger;

        _client = new SteamClient();
        _client.AddHandler(new UserStatsHandler());
        _callbacks = new CallbackManager(_client);
        _user = _client.GetHandler<SteamUser>()!;
        _friends = _client.GetHandler<SteamFriends>()!;
        _userStats = _client.GetHandler<UserStatsHandler>()!;
        _userStats.Logger = logger;

        _callbacks.Subscribe<SteamClient.ConnectedCallback>(OnConnected);
        _callbacks.Subscribe<SteamClient.DisconnectedCallback>(OnDisconnected);
        _callbacks.Subscribe<SteamUser.LoggedOnCallback>(OnLoggedOn);
        _callbacks.Subscribe<SteamUser.LoggedOffCallback>(OnLoggedOff);
        _callbacks.Subscribe<SteamUser.AccountInfoCallback>(OnAccountInfo);
        _callbacks.Subscribe<SteamUser.PlayingSessionStateCallback>(OnPlayingSessionState);
        _callbacks.Subscribe<SteamFriends.PersonaStateCallback>(OnPersonaState);
        _callbacks.Subscribe<SteamApps.LicenseListCallback>(OnLicenseList);
        _web = new SteamWebSession(MintWebLoginAsync);
        _storeClaimer = new StoreLicenseClaimer(
            package => _web.PostFormAsync(StoreFreeLicense.UrlFor(package), StoreFreeLicense.Form, CancellationToken.None),
            wait => Task.Delay(wait),
            logger);
        _farmer = new CardFarmer(this, _appsGate, (wait, token) => Task.Delay(wait, token), logger);

        // Account health: what the CM session pushes after logon.
        _client.AddHandler(new LimitedAccountHandler());
        _callbacks.Subscribe<SteamUser.WalletInfoCallback>(OnWalletInfo);
        _callbacks.Subscribe<SteamApps.VACStatusCallback>(OnVacStatus);
        _callbacks.Subscribe<LimitedAccountHandler.LimitedAccountCallback>(OnLimitedAccount);

        // Apps that already met their goal are never announced again, so a
        // restart doesn't quietly resume farming them.
        _activeApps = announcer.AppIds.Where(appId => !IsGoalReached(appId)).ToList();
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        cancellationToken.Register(() =>
        {
            _logger.Information("Stop requested, logging off");
            _stopping = true;
            _user.LogOff();
            _client.Disconnect();
        });

        _runToken = cancellationToken;

        if (_activeApps.Count == 0 && !_account.FarmCards)
        {
            _logger.Information("Every announced app already reached its goal — not connecting");
            _events.Add(_account.Username, "success", "All goals already reached — nothing to farm");
            Status = WorkerStatus.Stopped;
            return;
        }

        _announcer.SetApps(_activeApps);
        _logger.Information("Connecting to Steam, announcing apps {AppIds}", _activeApps);
        Status = WorkerStatus.Connecting;

        _client.Connect();

        if (_account.HumanizeHoursPerDay > 0 || _account.Profile != BehaviorProfile.Custom)
        {
            _ = HumanizeLoopAsync(cancellationToken);
        }

        _ = FlushStatsLoopAsync(cancellationToken);
        _ = PersonaVariationLoopAsync(cancellationToken);
        _ = AchievementLoopAsync(cancellationToken);

        if (_account.FarmCards)
        {
            _ = _farmer.RunAsync(cancellationToken);
        }

        while (_running)
        {
            await _callbacks.RunWaitCallbackAsync(CancellationToken.None);
        }

        Status = LastError is null ? WorkerStatus.Stopped : WorkerStatus.Error;
        _logger.Information("Worker stopped");
    }

    private async void OnConnected(SteamClient.ConnectedCallback callback)
    {
        _logger.Information("Connected to Steam");
        Status = WorkerStatus.Authenticating;
        _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterConnects);

        string? refreshToken = await _tokenProvider.GetTokenAsync(_client);

        if (refreshToken is null)
        {
            LastError = "Authentication failed — check password/Steam Guard code";
            _events.Add(_account.Username, "error", "Authentication failed");
            NotifyEvent(
                "Authentication failed",
                "Steam rejected the credentials.",
                DiscordNotifier.Red,
                fields: [("Action", "Check password / Steam Guard")]);
            _stopping = true;
            _client.Disconnect();
            return;
        }

        _user.LogOn(new SteamUser.LogOnDetails
        {
            Username = _account.Username,
            AccessToken = refreshToken,
            ShouldRememberPassword = true,
        });
    }

    private void OnLoggedOn(SteamUser.LoggedOnCallback callback)
    {
        if (callback.Result != EResult.OK)
        {
            LastError = $"Logon failed: {callback.Result}";
            _events.Add(_account.Username, "error", $"Logon failed: {callback.Result}");
            NotifyEvent(
                "Logon failed",
                "Steam refused the logon.",
                DiscordNotifier.Red,
                fields: [("Result", $"`{callback.Result}`")]);
            _logger.Error(
                "Logon failed: {Result} / {ExtendedResult}",
                callback.Result,
                callback.ExtendedResult);

            if (callback.Result is EResult.InvalidPassword or EResult.AccessDenied or EResult.Expired)
            {
                _logger.Warning("Stored token rejected — deleting it; set a password and start again");
                _tokenStore.Delete();
                _stopping = true;
            }

            return; // DisconnectedCallback follows and decides retry vs exit
        }

        LastError = null;
        _sessionConflict = false;
        _playingElsewhere = false;
        _reconnectAttempts = 0; // healthy logon resets the backoff
        _logger.Information("Logged on");
        _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterAuths);
        _lastLogonAt = DateTimeOffset.UtcNow;
        SteamId64 = _client.SteamID?.ConvertToUInt64();
        _ = FetchSteamPlaytimeAsync();
        _ = RefreshAchievementsAsync();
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
        _ = AnnounceWhenClearAsync();
    }

    private async Task AnnounceWhenClearAsync()
    {
        DateTimeOffset logon = _lastLogonAt;
        await Task.Delay(TimeSpan.FromSeconds(4));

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
            // so the recovery is announced whenever the presence comes back.
            if (_conflictNotified)
            {
                _ = ConfirmRecoveryAsync();
            }

            return;
        }

        _announcer.Announce(_client, _friends);
        Status = WorkerStatus.InGame;
        InGameSince = DateTimeOffset.UtcNow;

        if (!_conflictNotified)
        {
            // During a conflict episode the kick/relogon cycle would flood the log.
            _events.Add(_account.Username, "success", "Connected and shown in-game");
        }

        AnnounceInGame("Connected", "Now shown in-game", rateLimited: true);
    }

    /// <summary>
    /// Every return to the in-game state funnels here. During an open conflict
    /// episode the regular notice is replaced by a recovery watcher, so the
    /// account is never silently back in-game.
    /// </summary>
    private void AnnounceInGame(string title, string description, bool rateLimited)
    {
        if (_conflictNotified)
        {
            _ = ConfirmRecoveryAsync();
            return;
        }

        // Rate-limited on reconnects: a flapping connection would flood the webhook.
        if (rateLimited
            && DateTimeOffset.UtcNow - _lastConnectNotification <= TimeSpan.FromMinutes(10))
        {
            return;
        }

        _lastConnectNotification = DateTimeOffset.UtcNow;
        NotifyEvent(
            title,
            description,
            DiscordNotifier.Green,
            GameHeaderUrl,
            StatsFields(),
            titleUrl: StoreUrl);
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
            _account = updated;
            _announcer.SetRichPresence(updated.RichPresence);
            _announcer.SetCustomTitle(updated.CustomGameTitle);

            if (ApplyFarmToggle(updated))
            {
                // Card farming owns the announced set; only a new title is re-sent.
                if (titleChanged)
                {
                    _farmer.FitTitle();

                    if (Status == WorkerStatus.InGame)
                    {
                        _announcer.Announce(_client, _friends);
                    }
                }

                return true;
            }

            List<uint> apps = new List<uint> { updated.AppId }
                .Concat(updated.ExtraAppIds)
                .Where(appId => appId > 0)
                .Distinct()
                .Where(appId => !IsGoalReached(appId))
                .ToList();

            // Card farming picks its games at its next badges read.
            bool farmingPending = updated.FarmCards && !_farmer.IsDone;

            // Nothing announced before or after still falls through: unless card
            // farming is about to fill it, that session has nothing to show and must stop.
            if ((apps.Count > 0 || farmingPending) && apps.SequenceEqual(_activeApps))
            {
                // Same games: only a new custom title is re-sent in place; a
                // paused session picks it up on its next announce.
                if (titleChanged && Status == WorkerStatus.InGame)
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
            _unlockedBaseline = null;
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

                _ = RefreshAchievementsAsync();
                _ = FetchSteamPlaytimeAsync();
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

    private static string FormatMinutes(long minutes) =>
        minutes < 60 ? $"{minutes} min" : $"{minutes / 60.0:0.#} h";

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
    /// card: author line links to the profile, avatar always shown as the
    /// thumbnail (default Steam avatar until known), title optionally linking
    /// to the game's store page.
    /// </summary>
    private void NotifyEvent(
        string title,
        string description,
        uint color,
        string? imageUrl = null,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null) =>
        _notifier.NotifyBatch([BuildEmbed(title, description, color, imageUrl, fields, titleUrl)]);

    private DiscordNotifier.Embed BuildEmbed(
        string title,
        string description,
        uint color,
        string? imageUrl = null,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null,
        string? thumbnailUrl = null) =>
        new(
            title,
            description,
            color,
            ImageUrl: imageUrl,
            ThumbnailUrl: thumbnailUrl ?? AvatarUrl,
            Fields: fields,
            AuthorName: PersonaName ?? _account.Username,
            AuthorAvatarUrl: AvatarUrl,
            AuthorUrl: SteamId64 is { } steamId
                ? $"https://steamcommunity.com/profiles/{steamId}"
                : null,
            Url: titleUrl);

    private string StoreUrl => StoreUrlOf(_account.AppId);

    private string GameHeaderUrl => HeaderUrlOf(_account.AppId);

    private static string StoreUrlOf(uint appId) => $"https://store.steampowered.com/app/{appId}";

    private static string HeaderUrlOf(uint appId) =>
        $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/header.jpg";

    /// <summary>Display name of one of the announced apps, app id as the fallback.</summary>
    private string NameOf(uint appId) =>
        (appId == _account.AppId ? _account.GameName : null)
        ?? _gameNames.GetName(appId)
        ?? $"App {appId}";

    private List<(string Name, string Value)> StatsFields()
    {
        string gameName = NameOf(_account.AppId);
        long emulated = EmulatedMinutesTotal();
        int others = Math.Max(0, _activeApps.Count - 1);

        string gameValue = others > 0
            ? $"[{gameName}]({StoreUrl}) *+{others} more*"
            : $"[{gameName}]({StoreUrl})";

        List<(string, string)> fields =
        [
            ("Game", gameValue),
            ("Emulated", $"**{FormatMinutes(emulated)}**"),
            ("On Steam", SteamPlaytimeMinutes is { } steam ? $"**{FormatMinutes(steam)}**" : "—"),
        ];

        double goal = _account.GoalFor(_account.AppId);

        if (goal > 0)
        {
            double percent = Math.Min(100, emulated / (goal * 60) * 100);
            fields.Add(("Goal", $"{ProgressBar(percent)} {percent:0} % of {goal:0.#} h"));
        }

        return fields;
    }

    private static string ProgressBar(double percent)
    {
        int filled = (int)Math.Round(Math.Clamp(percent, 0, 100) / 20);
        return new string('▰', filled) + new string('▱', 5 - filled);
    }

    /// <summary>
    /// Pauses/resumes the presence to mimic human habits: a nightly sleep
    /// window plus two short daytime breaks, deterministic per account+day.
    /// </summary>
    private async Task HumanizeLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken);

                DateTimeOffset now = DateTimeOffset.UtcNow;
                // Manual pause wins: keep it paused, never auto-resume under it.
                bool shouldPause = _manualPaused || BehaviorSchedule.IsInBreak(_account, now);

                if (shouldPause && Status == WorkerStatus.InGame)
                {
                    _logger.Information("Humanized break starting");

                    long sessionMinutes = InGameSince is { } sessionStart
                        ? (long)(DateTimeOffset.UtcNow - sessionStart).TotalMinutes
                        : 0;

                    CommitSession();
                    _announcer.ClearPresence(_client, _friends);
                    Status = WorkerStatus.Paused;
                    _humanBreakStartedAt = now;
                    _events.Add(_account.Username, "muted", "Paused (human break)");

                    List<(string, string)> fields = StatsFields();
                    fields.Insert(1, ("Session", FormatMinutes(sessionMinutes)));

                    if (!_manualPaused && BehaviorSchedule.ScheduledBreakEndUtc(_account, now) is { } breakEnd)
                    {
                        long breakMinutes = (long)(breakEnd - now).TotalMinutes;
                        fields.Insert(
                            2,
                            ("Break", $"~{FormatMinutes(breakMinutes)} — back <t:{breakEnd.ToUnixTimeSeconds()}:t>"));
                    }

                    NotifyEvent(
                        "Paused (human break)",
                        "Presence paused to look human",
                        DiscordNotifier.Gray,
                        fields: fields);
                }
                else if (!shouldPause && Status == WorkerStatus.Paused)
                {
                    _logger.Information("Humanized break over, announcing again");
                    _announcer.Announce(_client, _friends);
                    Status = WorkerStatus.InGame;
                    InGameSince = DateTimeOffset.UtcNow;
                    _events.Add(_account.Username, "success", "Break over — back in-game");

                    List<(string, string)> fields = StatsFields();

                    if (_humanBreakStartedAt is { } breakStart)
                    {
                        fields.Insert(1, ("Was away", FormatMinutes((long)(now - breakStart).TotalMinutes)));
                        _humanBreakStartedAt = null;
                    }

                    NotifyEvent(
                        "Break over",
                        "Back in-game",
                        DiscordNotifier.Green,
                        fields: fields);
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
    private async Task PersonaVariationLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(Random.Shared.Next(20, 75)), cancellationToken);

                if (Status != WorkerStatus.InGame || _manualPaused || _client.SteamID is null)
                {
                    continue;
                }

                int roll = Random.Shared.Next(100);
                EPersonaState state = roll < 68
                    ? EPersonaState.Online
                    : roll < 90
                        ? EPersonaState.Away
                        : EPersonaState.Snooze;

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
    private async Task FlushStatsLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken);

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
    /// Once a day, parses the stored refresh token's JWT expiry and warns on
    /// Discord (once) when it expires within 7 days.
    /// </summary>
    private void CheckTokenExpiry()
    {
        if (DateTimeOffset.UtcNow - _lastTokenExpiryCheck < TimeSpan.FromHours(24))
        {
            return;
        }

        _lastTokenExpiryCheck = DateTimeOffset.UtcNow;

        if (SteamTokens.GetExpiry(_tokenStore.Load()) is not { } expiry)
        {
            return;
        }

        TimeSpan remaining = expiry - DateTimeOffset.UtcNow;

        if (remaining > TimeSpan.FromDays(7))
        {
            _tokenExpiryWarned = false; // token was renewed since the last warning
            return;
        }

        if (_tokenExpiryWarned)
        {
            return;
        }

        _tokenExpiryWarned = true;

        bool canReauth = !string.IsNullOrEmpty(_account.Password)
            && !string.IsNullOrEmpty(_account.SharedSecret);
        string action = canReauth
            ? "Password + shared secret are stored — re-auth will happen automatically."
            : "Set a password (and ideally a shared secret) so re-auth can happen without you.";

        _logger.Warning("Refresh token expires {Expiry} ({Days:0.#} days)", expiry, remaining.TotalDays);
        _events.Add(
            _account.Username,
            "warning",
            $"Refresh token expires in {Math.Max(0, remaining.TotalDays):0.#} day(s)");
        NotifyEvent(
            "Token expires soon",
            action,
            DiscordNotifier.Orange,
            fields: [("Expires", $"<t:{expiry.ToUnixTimeSeconds()}:R>")]);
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
            apps = _activeApps.ToArray();
        }

        foreach (uint appId in apps)
        {
            _statsStore.AddSeconds(_account.Username, appId, seconds);
        }
    }

    private bool IsGoalReached(uint appId)
    {
        double goal = _account.GoalFor(appId);

        return goal > 0
            && _statsStore.GetSeconds(_account.Username, appId) >= (long)(goal * 3600);
    }

    /// <summary>
    /// Drops every app that reached its goal from the announced set — it stops
    /// collecting playtime there and then — and shuts the worker down once
    /// nothing is left to farm. True when the worker is stopping.
    /// </summary>
    private bool CheckGoals()
    {
        if (_farmer.FarmApps is not null)
        {
            return false; // card farming decides the announced set while it runs
        }

        List<uint> reached;

        lock (_appsGate)
        {
            reached = _activeApps.Where(IsGoalReached).ToList();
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
                "🎯 Goal reached",
                $"{goal:0.#} h emulated on **{NameOf(appId)}**",
                DiscordNotifier.Green,
                HeaderUrlOf(appId),
                StatsFields(),
                titleUrl: StoreUrlOf(appId));
        }

        if (_activeApps.Count == 0)
        {
            _events.Add(_account.Username, "success", "All goals reached — stopped");
            NotifyEvent(
                "🏁 All goals reached",
                "Nothing left to farm, worker stopped",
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

            var response = await playerService.GetOwnedGames(request);

            if (response.Result == EResult.OK)
            {
                CPlayer_GetOwnedGames_Response.Game? game = response.Body.games
                    .FirstOrDefault(owned => owned.appid == (int)_account.AppId);
                SteamPlaytimeMinutes = game?.playtime_forever ?? 0;
            }
        }
        catch (Exception exception)
        {
            _logger.Debug(exception, "Could not fetch Steam playtime");
        }
    }

    /// <summary>
    /// Re-reads the achievements every 2 minutes while the session is live, so
    /// anything unlocked in the real game shows up on the profile on its own.
    /// </summary>
    private async Task AchievementLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _running)
            {
                await Task.Delay(TimeSpan.FromMinutes(2), cancellationToken);

                if (_client.SteamID is not null)
                {
                    await RefreshAchievementsAsync();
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
    private async Task RefreshAchievementsAsync()
    {
        if (_account.AppId == 0 || _client.SteamID is not { } steamId)
        {
            return;
        }

        try
        {
            CMsgClientGetUserStatsResponse? response = await _userStats.GetUserStatsAsync(
                _account.AppId, steamId, TimeSpan.FromSeconds(20), CancellationToken.None);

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
                await _achievementRates.GetAsync(_account.AppId, CancellationToken.None);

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
        catch (Exception exception)
        {
            _logger.Debug(exception, "Could not refresh achievements");
        }
    }

    /// <summary>
    /// Announces the achievements unlocked since the previous refresh, one
    /// embed each. The first refresh only records the baseline — otherwise
    /// every achievement already earned would be announced on each restart.
    /// </summary>
    private void NotifyNewUnlocks(IReadOnlyList<AchievementInfo> achievements)
    {
        HashSet<string> unlocked = achievements
            .Where(achievement => achievement.Unlocked)
            .Select(achievement => achievement.ApiName)
            .ToHashSet(StringComparer.Ordinal);

        if (_unlockedBaseline is null)
        {
            _unlockedBaseline = unlocked;
            return;
        }

        List<AchievementInfo> fresh = achievements
            .Where(achievement => achievement.Unlocked
                && !_unlockedBaseline.Contains(achievement.ApiName))
            .ToList();

        _unlockedBaseline = unlocked;

        if (fresh.Count == 0)
        {
            return;
        }

        foreach (AchievementInfo achievement in fresh)
        {
            _logger.Information("Achievement unlocked: {Name}", achievement.Name);
            _events.Add(
                _account.Username,
                "success",
                $"Achievement unlocked — {achievement.Name}");
        }

        string progress = $"**{unlocked.Count} / {achievements.Count}** achievements";
        List<DiscordNotifier.Embed> embeds;

        // A burst this large is the game re-reporting its whole set (schema or
        // ownership hiccup) rather than real play: one line instead of a flood.
        if (fresh.Count > 5)
        {
            embeds =
            [
                BuildEmbed(
                    $"🏆 {fresh.Count} achievements unlocked",
                    string.Join(", ", fresh.Take(10).Select(achievement => achievement.Name)),
                    DiscordNotifier.Pink,
                    fields: [("Game", $"[{NameOf(_account.AppId)}]({StoreUrl})"), ("Progress", progress)],
                    titleUrl: StoreUrl),
            ];
        }
        else
        {
            embeds = fresh
                .Select(achievement => BuildEmbed(
                    $"🏆 {achievement.Name}",
                    achievement.Description ?? string.Empty,
                    DiscordNotifier.Pink,
                    fields:
                    [
                        ("Game", $"[{NameOf(_account.AppId)}]({StoreUrl})"),
                        ("Rarity", achievement.GlobalPercent is { } percent
                            ? $"{percent:0.#} % of players"
                            : "—"),
                        ("Progress", progress),
                    ],
                    titleUrl: StoreUrl,
                    thumbnailUrl: AchievementIconUrl(achievement)))
                .ToList();
        }

        if (unlocked.Count == achievements.Count)
        {
            embeds.Add(BuildEmbed(
                "💯 100 % achievements",
                $"Every achievement of {NameOf(_account.AppId)} is unlocked",
                DiscordNotifier.Green,
                GameHeaderUrl,
                titleUrl: StoreUrl));
        }

        _notifier.NotifyBatch(embeds);
    }

    /// <summary>
    /// Asks Steam to grant the free-on-demand licenses of the given apps — the
    /// same thing the store's "Play game" button does for a free-to-play title.
    /// Nothing is enumerated: only these ids are requested, and Steam answers
    /// which ones it granted. A free-to-keep promotion the session refuses is
    /// claimed on the store when <paramref name="freePackages"/> names its free
    /// package. Apps that aren't free simply come back ungranted.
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

        SteamApps steamApps = _client.GetHandler<SteamApps>()!;
        List<uint> granted = [];
        List<uint> ungranted = [];
        List<uint> grantedPackages = [];
        List<string> failures = [];
        Dictionary<uint, string> reasons = [];
        bool first = true;

        // One request per app: Steam answers a whole batch with a single result
        // code, so one ungrantable id used to bury every other grant.
        foreach (uint appId in appIds.Where(id => id > 0).Distinct().Take(50))
        {
            if (!first)
            {
                // Steam rate-limits license requests fired back to back.
                await Task.Delay(TimeSpan.FromMilliseconds(400));
            }

            first = false;

            uint? packageId = freePackages is not null && freePackages.TryGetValue(appId, out uint package)
                ? package
                : null;

            (IReadOnlyList<uint> packages, string? failure) = await ClaimOneAsync(steamApps, appId, packageId);

            if (failure is null)
            {
                granted.Add(appId);
                grantedPackages.AddRange(packages);
            }
            else
            {
                ungranted.Add(appId);
                reasons[appId] = failure;
                failures.Add($"{NameOf(appId)} — {failure}");
            }
        }

        if (granted.Count > 0)
        {
            _logger.Information(
                "Free licenses granted for apps {AppIds} (packages {Packages})",
                granted,
                grantedPackages);
            _events.Add(
                _account.Username,
                "success",
                $"Free license added — {string.Join(", ", granted.Select(NameOf))}");
            NotifyEvent(
                "🎁 Free license added",
                string.Join(", ", granted.Select(NameOf)),
                DiscordNotifier.Green,
                fields: grantedPackages.Count > 0
                    ? [("Packages", $"`{string.Join(", ", grantedPackages.Distinct())}`")]
                    : null);
        }

        string message = granted.Count > 0
            ? failures.Count == 0
                ? $"Added {granted.Count} game(s)"
                : $"Added {granted.Count} game(s); skipped {string.Join("; ", failures)}"
            : $"Nothing added — {string.Join("; ", failures)}";

        return new FreeLicenseResult(
            granted.Count > 0,
            granted,
            message,
            Ungranted: ungranted,
            Reasons: reasons);
    }

    /// <summary>
    /// One app: the client session first — it grants free-on-demand apps — then,
    /// for a promotion it refuses, the store with the free package. The failure
    /// is null when Steam granted it.
    /// </summary>
    private async Task<(IReadOnlyList<uint> Packages, string? Failure)> ClaimOneAsync(
        SteamApps steamApps,
        uint appId,
        uint? packageId)
    {
        string failure;

        try
        {
            SteamApps.FreeLicenseCallback callback = await steamApps.RequestFreeLicense([appId]);

            // A free-on-demand app is granted as the *package* that carries
            // it, and Steam then leaves granted_appids empty. Counting only
            // GrantedApps reported every successful claim as "granted
            // nothing — not free (or already owned)".
            if (callback.GrantedApps.Count > 0 || callback.GrantedPackages.Count > 0)
            {
                return (callback.GrantedPackages.ToList(), null);
            }

            failure = DescribeFreeLicense(callback.Result);
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Free license request failed for {AppId}", appId);
            failure = exception.Message;
        }

        if (packageId is not { } package)
        {
            return ([], failure);
        }

        string? storeFailure = await _storeClaimer.ClaimAsync(package);
        return storeFailure is null ? ([package], null) : ([], storeFailure);
    }

    /// <summary>
    /// Plain-language reason for an app Steam refused to grant. An <c>OK</c> with
    /// no grant is deliberately ambiguous: Steam answers exactly that both for a
    /// game the account already holds and for a giveaway it only hands out from
    /// the store page, and the session cannot tell them apart.
    /// </summary>
    private static string DescribeFreeLicense(EResult result) => result switch
    {
        EResult.OK => "already on the account, or claimable only from the store page",
        EResult.AccessDenied or EResult.InvalidState or EResult.Invalid or EResult.Fail =>
            "not free on demand — claim it from the store page",
        EResult.RateLimitExceeded => "rate limited by Steam, retry in a minute",
        EResult.Timeout => "Steam did not answer in time",
        _ => result.ToString(),
    };

    /// <summary>Public CDN URL of an achievement icon, for Discord thumbnails.</summary>
    private string? AchievementIconUrl(AchievementInfo achievement) =>
        achievement.Icon is { Length: > 0 } icon
            ? $"https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/{_account.AppId}/{icon}"
            : null;

    /// <summary>
    /// Closes a conflict episode: waits for the presence to hold in-game for 90
    /// uninterrupted seconds, then announces the recovery once. A human break or
    /// a real play session in between only postpones the confirmation — it never
    /// cancels it, which used to leave the account silent for good. Gives up only
    /// when the account is kicked again (a new logon starts a fresh watcher).
    /// </summary>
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

            while (_running && !_stopping && _conflictNotified && _lastLogonAt == loggedOnAt)
            {
                await Task.Delay(TimeSpan.FromSeconds(10));

                if (Status != WorkerStatus.InGame)
                {
                    inGameSince = null; // paused / playing elsewhere: wait it out
                    continue;
                }

                inGameSince ??= DateTimeOffset.UtcNow;

                if (DateTimeOffset.UtcNow - inGameSince < TimeSpan.FromSeconds(90))
                {
                    continue;
                }

                _conflictNotified = false;
                _lastConnectNotification = DateTimeOffset.UtcNow;
                _events.Add(_account.Username, "success", "Reconnected — session stable");
                NotifyEvent(
                    "Reconnected",
                    "Session stable, back in-game",
                    DiscordNotifier.Green,
                    GameHeaderUrl,
                    StatsFields(),
                    titleUrl: StoreUrl);
                return;
            }
        }
        finally
        {
            _recoveryPending = false;
        }
    }

    private void OnAccountInfo(SteamUser.AccountInfoCallback callback)
    {
        PersonaName = callback.PersonaName;
    }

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
            AnnounceInGame("Back in-game", "Real game ended, emulation resumed", rateLimited: false);
        }
    }

    private void OnLoggedOff(SteamUser.LoggedOffCallback callback)
    {
        _logger.Warning("Logged off: {Result}", callback.Result);

        _sessionConflict = callback.Result
            is EResult.LoggedInElsewhere
            or EResult.LogonSessionReplaced;

        // A session conflict is a normal state (the account is simply being
        // used somewhere else), not an error.
        LastError = _sessionConflict ? null : $"Logged off: {callback.Result}";

        if (_sessionConflict)
        {
            _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterSessionConflicts);

            // One notification per conflict episode: a 15+ minute stable
            // session in between counts as a new episode.
            if (DateTimeOffset.UtcNow - _lastLogonAt > TimeSpan.FromMinutes(15))
            {
                _conflictNotified = false;
            }

            if (!_conflictNotified)
            {
                _conflictNotified = true;
                _events.Add(_account.Username, "warning", "Account in use elsewhere — backing off");
                NotifyEvent(
                    "Account in use elsewhere",
                    "Backing off, retrying every 5 min",
                    DiscordNotifier.Pink,
                    fields: StatsFields());
            }
        }
        else if (callback.Result != EResult.OK)
        {
            NotifyEvent(
                "Logged off",
                "Steam ended the session.",
                DiscordNotifier.Orange,
                fields: [("Result", $"`{callback.Result}`")]);
        }
    }

    private async void OnDisconnected(SteamClient.DisconnectedCallback callback)
    {
        CommitSession();
        PersonaState = null; // stale until the next connection reports it
        _statsStore.Increment(_account.Username, PlaytimeStatsStore.CounterDisconnects);

        if (callback.UserInitiated || _stopping)
        {
            _running = false;
            return;
        }

        TimeSpan delay;

        if (_sessionConflict)
        {
            // Conflict: reconnecting fast just keeps kicking the other session.
            delay = _reconnectDelay < TimeSpan.FromMinutes(5) ? TimeSpan.FromMinutes(5) : _reconnectDelay;
            Status = WorkerStatus.InUseElsewhere;
        }
        else
        {
            // Transient failure (Steam down, rate-limited, CM dropped): exponential
            // backoff capped at 5 min so we stop hammering the logon servers.
            _reconnectAttempts++;
            double seconds = Math.Min(
                _reconnectDelay.TotalSeconds * Math.Pow(2, _reconnectAttempts - 1),
                300);
            delay = TimeSpan.FromSeconds(seconds);
            Status = WorkerStatus.Connecting;
        }

        // Jitter so many accounts don't reconnect in lockstep (and look less botty).
        delay += TimeSpan.FromMilliseconds(Random.Shared.Next(0, 8000));

        _logger.Warning(
            "Disconnected, reconnecting in {Delay} (attempt {Attempt})", delay, _reconnectAttempts);
        await Task.Delay(delay);
        _client.Connect();
    }

    /// <summary>What the CM session reports about the account's standing; fields stay null until Steam sends them.</summary>
    public AccountHealth Health { get; private set; } = new();

    private void OnWalletInfo(SteamUser.WalletInfoCallback callback) =>
        UpdateHealth(Health with
        {
            WalletCents = callback.LongBalance,
            WalletCurrency = callback.HasWallet ? callback.Currency.ToString() : null,
        });

    private void OnVacStatus(SteamApps.VACStatusCallback callback) =>
        UpdateHealth(Health with { VacBannedApps = callback.BannedApps.Order().ToList() });

    private void OnLimitedAccount(LimitedAccountHandler.LimitedAccountCallback callback) =>
        UpdateHealth(Health with { IsLimited = callback.IsLimited });

    /// <summary>
    /// Stores the new reading and alerts once on a change that matters. The
    /// reading survives reconnects, so a ban that lands mid-run is caught;
    /// a restart starts from a fresh baseline.
    /// </summary>
    private void UpdateHealth(AccountHealth current)
    {
        HealthAlerts alerts = HealthChanges.Detect(Health, current);
        Health = current;

        if (alerts.NewVacBans.Count > 0)
        {
            string games = string.Join(", ", alerts.NewVacBans.Select(appId => $"[{NameOf(appId)}]({StoreUrlOf(appId)})"));
            _logger.Warning("New VAC ban on apps {AppIds}", alerts.NewVacBans);
            _events.Add(_account.Username, "error", $"New VAC ban — {string.Join(", ", alerts.NewVacBans.Select(NameOf))}");
            NotifyEvent("🚫 New VAC ban", games, DiscordNotifier.Red, fields: [("Total bans", $"**{current.VacBannedApps?.Count ?? 0}**")]);
        }

        if (alerts.BecameLimited)
        {
            _logger.Warning("Account became limited");
            _events.Add(_account.Username, "warning", "Account became limited");
            NotifyEvent("⚠️ Account limited", "Steam now reports this account as limited.", DiscordNotifier.Orange);
        }
    }

    #region Web session and store claims

    /// <summary>Store/community session of this account; its cookies stay in memory.</summary>
    private readonly SteamWebSession _web;

    private readonly StoreLicenseClaimer _storeClaimer;

    private void OnLicenseList(SteamApps.LicenseListCallback callback)
    {
        if (callback.Result == EResult.OK)
        {
            _storeClaimer.SetOwnedPackages(callback.LicenseList.Select(license => license.PackageID));
        }
    }

    /// <summary>
    /// <c>steamLoginSecure</c> value for the web session: an access token minted
    /// from the stored refresh token. Never logged.
    /// </summary>
    private async Task<string?> MintWebLoginAsync(CancellationToken cancellationToken)
    {
        if (_client.SteamID is not { } steamId || _tokenStore.Load() is not { } refreshToken)
        {
            return null;
        }

        try
        {
            SteamKit2.Authentication.AccessTokenGenerateResult result =
                await _client.Authentication.GenerateAccessTokenForAppAsync(steamId, refreshToken, allowRenewal: false);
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

    bool ICardFarmSession.KeepFarming => _account.FarmCards && _running;

    bool ICardFarmSession.CanReadBadges => _client.SteamID is not null && SteamId64 is not null && !_manualPaused;

    bool ICardFarmSession.HasCustomTitle => !string.IsNullOrEmpty(_account.CustomGameTitle);

    /// <summary>The page signed in as this account; a signed-out copy renews the session once.</summary>
    async Task<string?> ICardFarmSession.ReadBadgePageAsync(int page, CancellationToken cancellationToken)
    {
        if (SteamId64 is not { } steamId)
        {
            return null;
        }

        Uri url = new(BadgePage.UrlFor(steamId, page));

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (await _web.GetAsync(url, cancellationToken) is not { } response)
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

        if (started)
        {
            NotifyEvent(
                "🃏 Card farming started",
                $"Idling **{apps.Count}** game(s) for their trading cards",
                DiscordNotifier.Pink,
                HeaderUrlOf(apps[0]),
                [("Drops left", $"**{dropsLeft}**"), ("Games", FarmGameLinks(apps))],
                titleUrl: SteamId64 is { } steamId ? BadgePage.UrlFor(steamId, 1) : null);
        }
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
                "🃏 Card farming done",
                "No card drops remaining — back to the configured games",
                DiscordNotifier.Green,
                titleUrl: SteamId64 is { } steamId ? BadgePage.UrlFor(steamId, 1) : null);
        }

        if (wasFarming || _activeApps.Count == 0)
        {
            ApplyAccountUpdate(_account);
        }
    }

    /// <summary>
    /// Follows the toggle on an account edit. True while farming owns the
    /// announced set, so the edit leaves the games alone.
    /// </summary>
    private bool ApplyFarmToggle(AccountRecord updated)
    {
        if (!updated.FarmCards)
        {
            if (_farmer.TurnOff())
            {
                _events.Add(_account.Username, "muted", "Card farming turned off");
            }

            return false;
        }

        _ = _farmer.RunAsync(_runToken); // no-op when the loop already runs
        return _farmer.FarmApps is not null;
    }

    private string FarmGameLinks(IReadOnlyList<uint> apps) =>
        string.Join(", ", apps.Take(5).Select(appId => $"[{NameOf(appId)}]({StoreUrlOf(appId)})"))
        + (apps.Count > 5 ? $" *+{apps.Count - 5} more*" : string.Empty);

    #endregion
}
