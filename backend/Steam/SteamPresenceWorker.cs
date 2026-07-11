using Presence.Accounts;
using Presence.Authentication;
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
    private bool _running = true;
    private bool _stopping;
    private bool _sessionConflict;

    public WorkerStatus Status { get; private set; } = WorkerStatus.Stopped;

    public string? LastError { get; private set; }

    /// <summary>Start of the current in-game session, when one is active.</summary>
    public DateTimeOffset? InGameSince { get; private set; }

    /// <summary>Steam's own total playtime for the announced app, in minutes.</summary>
    public long? SteamPlaytimeMinutes { get; private set; }

    public SteamPresenceWorker(
        AccountRecord account,
        TimeSpan reconnectDelay,
        IRefreshTokenProvider tokenProvider,
        ITokenStore tokenStore,
        IGamePresenceAnnouncer announcer,
        PlaytimeStatsStore statsStore,
        ILogger logger)
    {
        _statsStore = statsStore;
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

        string? refreshToken = await _tokenProvider.GetTokenAsync(_client);

        if (refreshToken is null)
        {
            LastError = "Authentication failed — check password/Steam Guard code";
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
        _logger.Information("Logged on");
        _announcer.Announce(_client, _friends);
        Status = WorkerStatus.InGame;
        InGameSince = DateTimeOffset.UtcNow;
        _ = FetchSteamPlaytimeAsync();
    }

    private void CommitSession()
    {
        if (InGameSince is { } start)
        {
            InGameSince = null;
            _statsStore.AddSeconds(
                _account.Username,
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

    private void OnLoggedOff(SteamUser.LoggedOffCallback callback)
    {
        _logger.Warning("Logged off: {Result}", callback.Result);

        _sessionConflict = callback.Result
            is EResult.LoggedInElsewhere
            or EResult.LogonSessionReplaced;

        // A session conflict is a normal state (the account is simply being
        // used somewhere else), not an error.
        LastError = _sessionConflict ? null : $"Logged off: {callback.Result}";
    }

    private async void OnDisconnected(SteamClient.DisconnectedCallback callback)
    {
        CommitSession();

        if (callback.UserInitiated || _stopping)
        {
            _running = false;
            return;
        }

        // On a session conflict, back off: reconnecting fast just keeps kicking
        // the other session back and forth.
        TimeSpan delay = _sessionConflict && _reconnectDelay < TimeSpan.FromMinutes(5)
            ? TimeSpan.FromMinutes(5)
            : _reconnectDelay;

        Status = _sessionConflict ? WorkerStatus.InUseElsewhere : WorkerStatus.Connecting;
        _logger.Warning("Disconnected, reconnecting in {Delay}", delay);
        await Task.Delay(delay);
        _client.Connect();
    }
}
