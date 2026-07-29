using Serilog;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

public sealed class GamePresenceAnnouncer : IGamePresenceAnnouncer
{
    private IReadOnlyList<uint> _appIds;
    private IReadOnlyDictionary<string, string>? _richPresence;
    private readonly ILogger _logger;

    public GamePresenceAnnouncer(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<string, string>? richPresence,
        ILogger logger)
    {
        _appIds = appIds;
        _richPresence = richPresence;
        _logger = logger;
    }

    public IReadOnlyList<uint> AppIds => _appIds;

    public void SetApps(IReadOnlyList<uint> appIds) => _appIds = appIds;

    public void SetRichPresence(IReadOnlyDictionary<string, string>? richPresence) =>
        _richPresence = richPresence;

    public void Announce(SteamClient client, SteamFriends friends)
    {
        friends.SetPersonaState(EPersonaState.Online);

        ClientMsgProtobuf<CMsgClientGamesPlayed> message = new(EMsg.ClientGamesPlayed);

        foreach (uint appId in _appIds)
        {
            message.Body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed
            {
                game_id = new GameID(appId),
            });
        }

        client.Send(message);
        UploadRichPresence(client);
        _logger.Information("Now shown in-game: {AppIds}", string.Join(", ", _appIds));
    }

    public void ClearPresence(SteamClient client, SteamFriends friends)
    {
        friends.SetPersonaState(EPersonaState.Snooze);
        client.Send(new ClientMsgProtobuf<CMsgClientGamesPlayed>(EMsg.ClientGamesPlayed));
        _logger.Information("Presence paused (humanized break)");
    }

    /// <summary>
    /// Uploads the configured game-specific rich presence tokens (what friends
    /// see as "In Lobby" / "In a Match") for the primary app.
    /// </summary>
    private void UploadRichPresence(SteamClient client)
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

        client.Send(upload);
        _logger.Debug("Rich presence uploaded ({Count} key(s))", _richPresence.Count);
    }
}
