using Presence.Accounts;
using Serilog;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>The calls an announce makes on the CM connection; tests replace it.</summary>
internal interface IPresenceChannel
{
    bool IsConnected { get; }

    void SetPersonaState(EPersonaState state);

    void Send(IClientMsg message);
}

internal sealed class GamePresenceAnnouncer : IGamePresenceAnnouncer
{
    /// <summary>Entries Steam accepts in one ClientGamesPlayed, the custom title included.</summary>
    public const int MaxGamesPlayed = 32;

    /// <summary>ASF waits this long between the clearing send and the titled one.</summary>
    private static readonly TimeSpan TitleResendDelay = TimeSpan.FromMilliseconds(500);

    private IReadOnlyList<uint> _appIds;
    private IReadOnlyDictionary<string, string>? _richPresence;
    private string? _customTitle;
    private OnlineStatus _onlineStatus;
    private int _generation;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly ILogger _logger;

    public GamePresenceAnnouncer(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<string, string>? richPresence,
        string? customTitle,
        Func<TimeSpan, Task> delay,
        ILogger logger)
    {
        _appIds = appIds;
        _richPresence = richPresence;
        _customTitle = customTitle;
        _delay = delay;
        _logger = logger;
    }

    public IReadOnlyList<uint> AppIds => _appIds;

    // A copy: the caller keeps editing its list while a titled announce waits off-lock.
    public void SetApps(IReadOnlyList<uint> appIds) => _appIds = appIds.ToArray();

    public void SetRichPresence(IReadOnlyDictionary<string, string>? richPresence) =>
        _richPresence = richPresence;

    public void SetCustomTitle(string? customTitle) => _customTitle = customTitle;

    public void SetOnlineStatus(OnlineStatus status) => _onlineStatus = status;

    /// <summary>
    /// The games-played list: the custom title first as a non-Steam shortcut
    /// (ASF's CustomGamePlayedWhileIdle), then the real apps, which keep
    /// collecting playtime. The title is dropped rather than an app when the
    /// list would exceed Steam's limit.
    /// </summary>
    public static CMsgClientGamesPlayed BuildGamesPlayed(IReadOnlyList<uint> appIds, string? customTitle)
    {
        CMsgClientGamesPlayed body = new();

        if (!string.IsNullOrEmpty(customTitle) && appIds.Count < MaxGamesPlayed)
        {
            body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed
            {
                game_extra_info = customTitle,
                game_id = new GameID { AppType = GameID.GameType.Shortcut, ModID = uint.MaxValue },
            });
        }

        foreach (uint appId in appIds.Take(MaxGamesPlayed))
        {
            body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed { game_id = new GameID(appId) });
        }

        return body;
    }

    public void Announce(SteamClient client, SteamFriends friends) =>
        Announce(new SteamPresenceChannel(client, friends));

    public void ClearPresence(SteamClient client, SteamFriends friends) =>
        ClearPresence(new SteamPresenceChannel(client, friends));

    public void Announce(IPresenceChannel channel)
    {
        channel.SetPersonaState(SessionRules.PinnedPersona(_onlineStatus) ?? EPersonaState.Online);
        int generation = Interlocked.Increment(ref _generation);

        if (string.IsNullOrEmpty(_customTitle))
        {
            SendGamesPlayed(channel);
            return;
        }

        // Steam only shows a shortcut title that arrives on a non-playing
        // session (ASF works around it the same way): clear, then announce.
        channel.Send(new ClientMsgProtobuf<CMsgClientGamesPlayed>(EMsg.ClientGamesPlayed));
        _ = SendAfterClearAsync(channel, generation);
    }

    public void ClearPresence(IPresenceChannel channel)
    {
        Interlocked.Increment(ref _generation); // cancels a titled announce still waiting
        channel.SetPersonaState(SessionRules.PinnedPersona(_onlineStatus) ?? EPersonaState.Snooze);
        channel.Send(new ClientMsgProtobuf<CMsgClientGamesPlayed>(EMsg.ClientGamesPlayed));
        _logger.Information("Presence paused (humanized break)");
    }

    private async Task SendAfterClearAsync(IPresenceChannel channel, int generation)
    {
        await _delay(TitleResendDelay).ConfigureAwait(false);

        // A clear or a newer announce came in meanwhile: this one is stale.
        if (Volatile.Read(ref _generation) == generation && channel.IsConnected)
        {
            SendGamesPlayed(channel);
        }
    }

    private void SendGamesPlayed(IPresenceChannel channel)
    {
        ClientMsgProtobuf<CMsgClientGamesPlayed> message = new(EMsg.ClientGamesPlayed);
        message.Body.games_played.AddRange(BuildGamesPlayed(_appIds, _customTitle).games_played);

        channel.Send(message);
        UploadRichPresence(channel);
        _logger.Information(
            "Now shown in-game: {AppIds}{Title}",
            string.Join(", ", _appIds),
            string.IsNullOrEmpty(_customTitle) ? string.Empty : $" as \"{_customTitle}\"");
    }

    /// <summary>
    /// Uploads the configured game-specific rich presence tokens (what friends
    /// see as "In Lobby" / "In a Match") for the primary app.
    /// </summary>
    private void UploadRichPresence(IPresenceChannel channel)
    {
        if (_richPresence is not { Count: > 0 } || _appIds.Count == 0)
        {
            return;
        }

        KeyValue root = new("RP");

        foreach ((string key, string value) in _richPresence)
        {
            root.Children.Add(new KeyValue(key, value));
        }

        using MemoryStream stream = new();
        root.SaveToStream(stream, asBinary: true);

        ClientMsgProtobuf<CMsgClientRichPresenceUpload> upload = new(EMsg.ClientRichPresenceUpload);
        upload.ProtoHeader.routing_appid = _appIds[0];
        upload.Body.rich_presence_kv = stream.ToArray();

        channel.Send(upload);
        _logger.Debug("Rich presence uploaded ({Count} key(s))", _richPresence.Count);
    }

    private sealed class SteamPresenceChannel(SteamClient client, SteamFriends friends) : IPresenceChannel
    {
        public bool IsConnected => client.IsConnected;

        public void SetPersonaState(EPersonaState state) => friends.SetPersonaState(state);

        public void Send(IClientMsg message) => client.Send(message);
    }
}
