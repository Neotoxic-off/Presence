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
public sealed class SteamPresenceWorker
{
    private readonly AccountRecord _account;
    private readonly TimeSpan _reconnectDelay;
    private readonly IRefreshTokenProvider _tokenProvider;
    private readonly ITokenStore _tokenStore;
    private readonly IGamePresenceAnnouncer _announcer;
    private readonly ILogger _logger;

    private readonly SteamClient _client;
    private readonly CallbackManager _callbacks;
    private readonly SteamUser _user;
    private readonly SteamFriends _friends;

    private readonly PlaytimeStatsStore _statsStore;
    private readonly DiscordNotifier _notifier;
    private readonly GameNameResolver _gameNames;
    private readonly EventLog _events;
    private bool _running = true;
    private bool _stopping;
    private bool _sessionConflict;
    private DateTimeOffset _lastConnectNotification = DateTimeOffset.MinValue;
    private DateTimeOffset _lastLogonAt = DateTimeOffset.MinValue;
    private bool _conflictNotified;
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

    private string? AvatarUrl =>
        AvatarHash is null
            ? null
            : $"https://avatars.akamai.steamstatic.com/{AvatarHash}_full.jpg";

    private DateTimeOffset _lastProfileRefresh = DateTimeOffset.MinValue;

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
        ILogger logger)
    {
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
        _callbacks = new CallbackManager(_client);
        _user = _client.GetHandler<SteamUser>()!;
        _friends = _client.GetHandler<SteamFriends>()!;

        _callbacks.Subscribe<SteamClient.ConnectedCallback>(OnConnected);
        _callbacks.Subscribe<SteamClient.DisconnectedCallback>(OnDisconnected);
        _callbacks.Subscribe<SteamUser.LoggedOnCallback>(OnLoggedOn);
        _callbacks.Subscribe<SteamUser.LoggedOffCallback>(OnLoggedOff);
        _callbacks.Subscribe<SteamUser.AccountInfoCallback>(OnAccountInfo);
        _callbacks.Subscribe<SteamUser.PlayingSessionStateCallback>(OnPlayingSessionState);
        _callbacks.Subscribe<SteamFriends.PersonaStateCallback>(OnPersonaState);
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

        _logger.Information("Connecting to Steam, announcing app {AppId}", _account.AppId);
        Status = WorkerStatus.Connecting;

        _client.Connect();

        if (_account.HumanizeHoursPerDay > 0 || _account.WeeklySchedule is not null)
        {
            _ = HumanizeLoopAsync(cancellationToken);
        }

        _ = FlushStatsLoopAsync(cancellationToken);
        _ = PersonaVariationLoopAsync(cancellationToken);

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
                "Check password / Steam Guard",
                DiscordNotifier.Red);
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
                $"{callback.Result}",
                DiscordNotifier.Red);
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
        _ = FetchSteamPlaytimeAsync();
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
            return;
        }

        _announcer.Announce(_client, _friends);
        Status = WorkerStatus.InGame;
        InGameSince = DateTimeOffset.UtcNow;

        // Recovering from a conflict: confirm the session held ~90s, then send a
        // single "Reconnected" (avoids flap spam without a 15-minute silence).
        if (_conflictNotified)
        {
            _ = ConfirmRecoveryAsync();
        }

        // Rate-limited, and silent during a conflict episode (the kick/relogon
        // cycle would otherwise flood the webhook).
        if (!_conflictNotified
            && DateTimeOffset.UtcNow - _lastConnectNotification > TimeSpan.FromMinutes(10))
        {
            _lastConnectNotification = DateTimeOffset.UtcNow;
            _events.Add(_account.Username, "success", "Connected and shown in-game");
            NotifyEvent(
                "Connected",
                "Now shown in-game",
                DiscordNotifier.Green,
                $"https://cdn.akamai.steamstatic.com/steam/apps/{_account.AppId}/header.jpg",
                StatsFields());
        }
    }

    public uint AppId => _account.AppId;

    public bool IsManuallyPaused => _manualPaused;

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

    /// <summary>Sends a Discord embed authored by the player (name + avatar).</summary>
    private void NotifyEvent(
        string title,
        string description,
        uint color,
        string? imageUrl = null,
        IReadOnlyList<(string Name, string Value)>? fields = null)
    {
        _notifier.Notify(
            title,
            description,
            color,
            imageUrl: imageUrl,
            thumbnailUrl: null,
            fields: fields,
            authorName: PersonaName ?? _account.Username,
            authorAvatarUrl: AvatarUrl);
    }

    private List<(string Name, string Value)> StatsFields()
    {
        string gameName =
            _account.GameName ?? _gameNames.GetName(_account.AppId) ?? $"App {_account.AppId}";
        long emulated = EmulatedMinutesTotal();

        List<(string, string)> fields =
        [
            ("Game", $"{gameName} ({_account.AppId})"),
            ("Emulated", FormatMinutes(emulated)),
            ("On Steam", SteamPlaytimeMinutes is { } steam ? FormatMinutes(steam) : "—"),
        ];

        if (_account.GoalHours > 0)
        {
            double percent = Math.Min(100, emulated / (_account.GoalHours * 60) * 100);
            fields.Add(("Goal", $"{percent:0} % of {_account.GoalHours} h"));
        }

        return fields;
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
                bool shouldPause = _manualPaused
                    || IsScheduledOff(now)
                    || (_account.HumanizeHoursPerDay > 0 && IsInHumanBreak(now));

                if (shouldPause && Status == WorkerStatus.InGame)
                {
                    _logger.Information("Humanized break starting");

                    long sessionMinutes = InGameSince is { } sessionStart
                        ? (long)(DateTimeOffset.UtcNow - sessionStart).TotalMinutes
                        : 0;

                    CommitSession();
                    _announcer.ClearPresence(_client, _friends);
                    Status = WorkerStatus.Paused;
                    _events.Add(_account.Username, "muted", "Paused (human break)");

                    List<(string, string)> fields = StatsFields();
                    fields.Insert(1, ("Session", FormatMinutes(sessionMinutes)));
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
                    NotifyEvent(
                        "Break over",
                        "Back in-game",
                        DiscordNotifier.Green,
                        fields: StatsFields());
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    private bool IsScheduledOff(DateTimeOffset nowUtc)
    {
        string? schedule = _account.WeeklySchedule;

        if (schedule is null || schedule.Length != 168)
        {
            return false;
        }

        int index = (int)nowUtc.UtcDateTime.DayOfWeek * 24 + nowUtc.UtcDateTime.Hour;
        return schedule[index] == '0';
    }

    private bool IsInHumanBreak(DateTimeOffset nowUtc)
    {
        DateTime day = nowUtc.UtcDateTime.Date;
        double hoursNow = (nowUtc.UtcDateTime - day).TotalHours;

        double totalHours = Math.Min(_account.HumanizeHoursPerDay, 20);
        double sleepHours = totalHours * 0.75;
        double breakHours = totalHours - sleepHours;

        if (InWindow(hoursNow, SleepStartFor(day), sleepHours))
        {
            return true;
        }

        // Yesterday's sleep window can spill past midnight into today.
        if (InWindow(hoursNow + 24, SleepStartFor(day.AddDays(-1)), sleepHours))
        {
            return true;
        }

        if (breakHours > 0)
        {
            double phase = AccountPhase();
            Random breakRandom = new(DailySeed(day) ^ 0x5EED);
            double firstBreak = 9 + phase * 3 + breakRandom.NextDouble() * 3;   // ~09:00-15:00
            double secondBreak = 16 + phase * 2 + breakRandom.NextDouble() * 3; // ~16:00-21:00
            double half = breakHours / 2;

            if (InWindow(hoursNow, firstBreak, half) || InWindow(hoursNow, secondBreak, half))
            {
                return true;
            }
        }

        return false;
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

    /// <summary>Stable 0..1 "personality" per account, so accounts never move in lockstep.</summary>
    private double AccountPhase()
    {
        int hash = 17;

        foreach (char character in _account.Username.ToLowerInvariant())
        {
            hash = unchecked(hash * 31 + character);
        }

        return (Math.Abs(hash) % 1000) / 1000.0;
    }

    /// <summary>Per-account bedtime (21:30–01:30) plus ±30 min of daily jitter.</summary>
    private double SleepStartFor(DateTime day)
    {
        double baseBedtime = 21.5 + AccountPhase() * 4.0;
        Random daily = new(DailySeed(day));
        return baseBedtime + (daily.NextDouble() - 0.5);
    }

    private int DailySeed(DateTime day)
    {
        int seed = day.Year * 1000 + day.DayOfYear;

        foreach (char character in _account.Username.ToLowerInvariant())
        {
            seed = unchecked(seed * 31 + character);
        }

        return seed;
    }

    private static bool InWindow(double nowHours, double startHours, double durationHours) =>
        nowHours >= startHours && nowHours < startHours + durationHours;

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
                    _statsStore.AddSeconds(
                        _account.Username,
                        _account.AppId,
                        (long)(now - start).TotalSeconds);
                }

                // Refresh persona name + avatar once a day.
                if (Status is WorkerStatus.InGame or WorkerStatus.Paused or WorkerStatus.PlayingElsewhere
                    && DateTimeOffset.UtcNow - _lastProfileRefresh > TimeSpan.FromHours(24))
                {
                    RefreshProfile();
                }

                if (_account.GoalHours > 0
                    && _statsStore.GetSeconds(_account.Username, _account.AppId)
                        >= (long)(_account.GoalHours * 3600))
                {
                    _logger.Information("Goal of {Goal}h reached — stopping worker", _account.GoalHours);
                    _events.Add(_account.Username, "success", $"Goal of {_account.GoalHours} h reached — stopped");
                    NotifyEvent(
                        "🎯 Goal reached",
                        $"{_account.GoalHours} h emulated, worker stopped",
                        DiscordNotifier.Green,
                        $"https://cdn.akamai.steamstatic.com/steam/apps/{_account.AppId}/header.jpg",
                        StatsFields());
                    _stopping = true;
                    _user.LogOff();
                    _client.Disconnect();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    private void CommitSession()
    {
        if (InGameSince is { } start)
        {
            InGameSince = null;
            _statsStore.AddSeconds(
                _account.Username,
                _account.AppId,
                (long)(DateTimeOffset.UtcNow - start).TotalSeconds);
        }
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

    private async Task ConfirmRecoveryAsync()
    {
        DateTimeOffset loggedOnAt = _lastLogonAt;
        await Task.Delay(TimeSpan.FromSeconds(90));

        // Still up, same session, not kicked again → the conflict is over.
        if (_conflictNotified
            && Status == WorkerStatus.InGame
            && _lastLogonAt == loggedOnAt)
        {
            _conflictNotified = false;
            _events.Add(_account.Username, "success", "Reconnected — session stable");
            NotifyEvent(
                "Reconnected",
                "Session stable, back in-game",
                DiscordNotifier.Green,
                fields: StatsFields());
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
                $"{callback.Result}",
                DiscordNotifier.Orange);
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
}
