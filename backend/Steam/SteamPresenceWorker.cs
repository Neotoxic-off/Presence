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
    private readonly UserStatsHandler _userStats;
    private readonly AchievementRates _achievementRates;

    private readonly PlaytimeStatsStore _statsStore;
    private readonly DiscordNotifier _notifier;
    private readonly GameNameResolver _gameNames;
    private readonly EventLog _events;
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

        if (_account.HumanizeHoursPerDay > 0 || _account.Profile != BehaviorProfile.Custom)
        {
            _ = HumanizeLoopAsync(cancellationToken);
        }

        _ = FlushStatsLoopAsync(cancellationToken);
        _ = PersonaVariationLoopAsync(cancellationToken);
        _ = AchievementLoopAsync(cancellationToken);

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
        string? titleUrl = null)
    {
        _notifier.NotifyBatch([
            new DiscordNotifier.Embed(
                title,
                description,
                color,
                ImageUrl: imageUrl,
                ThumbnailUrl: AvatarUrl,
                Fields: fields,
                AuthorName: PersonaName ?? _account.Username,
                AuthorAvatarUrl: AvatarUrl,
                AuthorUrl: SteamId64 is { } steamId
                    ? $"https://steamcommunity.com/profiles/{steamId}"
                    : null,
                Url: titleUrl),
        ]);
    }

    private string StoreUrl => $"https://store.steampowered.com/app/{_account.AppId}";

    private string GameHeaderUrl =>
        $"https://cdn.akamai.steamstatic.com/steam/apps/{_account.AppId}/header.jpg";

    private List<(string Name, string Value)> StatsFields()
    {
        string gameName =
            _account.GameName ?? _gameNames.GetName(_account.AppId) ?? $"App {_account.AppId}";
        long emulated = EmulatedMinutesTotal();

        string gameValue = _account.ExtraAppIds.Count > 0
            ? $"[{gameName}]({StoreUrl}) *+{_account.ExtraAppIds.Count} more*"
            : $"[{gameName}]({StoreUrl})";

        List<(string, string)> fields =
        [
            ("Game", gameValue),
            ("Emulated", $"**{FormatMinutes(emulated)}**"),
            ("On Steam", SteamPlaytimeMinutes is { } steam ? $"**{FormatMinutes(steam)}**" : "—"),
        ];

        if (_account.GoalHours > 0)
        {
            double percent = Math.Min(100, emulated / (_account.GoalHours * 60) * 100);
            fields.Add(("Goal", $"{ProgressBar(percent)} {percent:0} % of {_account.GoalHours} h"));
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
                bool shouldPause = _manualPaused || IsInHumanBreak(now);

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

                    if (!_manualPaused && ScheduledBreakEndUtc(now) is { } breakEnd)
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

    private bool IsInHumanBreak(DateTimeOffset nowUtc) => HumanBreakEndUtc(nowUtc) is not null;

    /// <summary>
    /// End (UTC) of the schedule window containing <paramref name="nowUtc"/>,
    /// or null when no window is active. Windows come from the account's
    /// behavior profile and are deterministic per account+day.
    /// </summary>
    private DateTimeOffset? HumanBreakEndUtc(DateTimeOffset nowUtc)
    {
        DateTime day = nowUtc.UtcDateTime.Date;
        double hoursNow = (nowUtc.UtcDateTime - day).TotalHours;

        foreach ((double start, double duration) in ScheduleWindowsFor(day))
        {
            if (InWindow(hoursNow, start, duration))
            {
                return WindowEnd(day, start, duration);
            }
        }

        // Yesterday's windows can spill past midnight into today.
        foreach ((double start, double duration) in ScheduleWindowsFor(day.AddDays(-1)))
        {
            if (InWindow(hoursNow + 24, start, duration))
            {
                return WindowEnd(day.AddDays(-1), start, duration);
            }
        }

        return null;
    }

    private IEnumerable<(double Start, double Duration)> ScheduleWindowsFor(DateTime day) =>
        _account.Profile switch
        {
            BehaviorProfile.Human => HumanWindows(day),
            BehaviorProfile.Nerd => NerdWindows(day),
            BehaviorProfile.Shared => SharedWindows(day),
            _ => CustomWindows(day),
        };

    /// <summary>Legacy schedule: HumanizeHoursPerDay = sleep (75 %) + two half-breaks.</summary>
    private IEnumerable<(double Start, double Duration)> CustomWindows(DateTime day)
    {
        double totalHours = Math.Min(_account.HumanizeHoursPerDay, 20);

        if (totalHours <= 0)
        {
            yield break;
        }

        double sleepHours = totalHours * 0.75;
        double breakHours = totalHours - sleepHours;

        yield return (SleepStartFor(day), sleepHours);

        if (breakHours > 0)
        {
            double phase = AccountPhase();
            Random breakRandom = new(DailySeed(day) ^ 0x5EED);
            double firstBreak = 9 + phase * 3 + breakRandom.NextDouble() * 3;   // ~09:00-15:00
            double secondBreak = 16 + phase * 2 + breakRandom.NextDouble() * 3; // ~16:00-21:00
            double half = breakHours / 2;

            yield return (firstBreak, half);
            yield return (secondBreak, half);
        }
    }

    /// <summary>
    /// Normal person: ~8 h sleep, a work/school block on weekdays plus dinner,
    /// longer outings on weekends. Plays ~4-7 h/day, more on weekends.
    /// </summary>
    private IEnumerable<(double Start, double Duration)> HumanWindows(DateTime day)
    {
        Random daily = new(DailySeed(day) ^ 0x48AB);
        double phase = AccountPhase();

        // Bedtime 22:30-00:30 per account, 7.5-8.5 h of sleep.
        double bedtime = 22.5 + phase * 2 + (daily.NextDouble() - 0.5);
        yield return (bedtime, 7.5 + daily.NextDouble());

        bool weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

        if (!weekend)
        {
            // Work/school ~08:15-17:30, then dinner.
            double workStart = 8.25 + phase * 1.5 + (daily.NextDouble() - 0.5) * 0.5;
            yield return (workStart, 8.5 + daily.NextDouble());
            yield return (19 + daily.NextDouble(), 0.5 + daily.NextDouble() * 0.5);
        }
        else
        {
            // Two daytime outings + dinner.
            yield return (10 + daily.NextDouble() * 2, 1.5 + daily.NextDouble() * 1.5);
            yield return (15 + daily.NextDouble() * 2, 1 + daily.NextDouble() * 2);
            yield return (19.5 + daily.NextDouble(), 0.5 + daily.NextDouble() * 0.5);
        }
    }

    /// <summary>
    /// Heavy gamer: sleeps late (01:30-03:30) and short (6-7.5 h), only meal
    /// breaks during the day. Guarantees well over 8 h in-game (~15 h typical).
    /// </summary>
    private IEnumerable<(double Start, double Duration)> NerdWindows(DateTime day)
    {
        Random daily = new(DailySeed(day) ^ 0x4E5D);
        double phase = AccountPhase();

        // Bedtime past midnight: expressed as >24 h so it spills into the next day.
        double bedtime = 25.5 + phase * 2 + (daily.NextDouble() - 0.5);
        yield return (bedtime, 6 + daily.NextDouble() * 1.5);

        // Lunch + dinner, occasionally a third short break.
        yield return (12.5 + daily.NextDouble() * 1.5, 0.4 + daily.NextDouble() * 0.35);
        yield return (19 + daily.NextDouble() * 1.5, 0.5 + daily.NextDouble() * 0.5);

        if (daily.NextDouble() < 0.5)
        {
            yield return (16 + daily.NextDouble() * 2, 0.25 + daily.NextDouble() * 0.25);
        }
    }

    /// <summary>
    /// Shared account (several people trading off): no sleep window, just 3-6
    /// short scattered gaps, rarely a longer one. ~21-23 h/day in-game.
    /// </summary>
    private IEnumerable<(double Start, double Duration)> SharedWindows(DateTime day)
    {
        Random daily = new(DailySeed(day) ^ 0x54A2);
        int gaps = 3 + daily.Next(4);

        for (int i = 0; i < gaps; i++)
        {
            yield return (daily.NextDouble() * 24, 0.25 + daily.NextDouble() * 0.75);
        }

        if (daily.NextDouble() < 0.15)
        {
            yield return (daily.NextDouble() * 24, 1.5 + daily.NextDouble() * 1.5);
        }
    }

    private static DateTimeOffset WindowEnd(DateTime day, double startHours, double durationHours) =>
        new DateTimeOffset(day, TimeSpan.Zero).AddHours(startHours + durationHours);

    /// <summary>
    /// End of the current pause as announced: chains contiguous windows (e.g. a
    /// break running into the sleep window) so the announced resume time matches
    /// when the loop will actually resume.
    /// </summary>
    private DateTimeOffset? ScheduledBreakEndUtc(DateTimeOffset nowUtc)
    {
        DateTimeOffset? end = HumanBreakEndUtc(nowUtc);

        // The loop re-checks every minute, so a window starting within a minute
        // of the previous one keeps the presence paused with no new notification.
        for (int guard = 0; guard < 8 && end is { } current; guard++)
        {
            DateTimeOffset? next = HumanBreakEndUtc(current.AddMinutes(1));

            if (next is null || next <= current)
            {
                break;
            }

            end = next;
        }

        return end;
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

                CheckTokenExpiry();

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
                        GameHeaderUrl,
                        StatsFields(),
                        titleUrl: StoreUrl);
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
        }
        catch (Exception exception)
        {
            _logger.Debug(exception, "Could not refresh achievements");
        }
    }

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
}
