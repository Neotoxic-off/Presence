using Serilog;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

public sealed class GamePresenceAnnouncer : IGamePresenceAnnouncer
{
    private readonly uint _appId;
    private readonly ILogger _logger;

    public GamePresenceAnnouncer(uint appId, ILogger logger)
    {
        _appId = appId;
        _logger = logger;
    }

    public void Announce(SteamClient client, SteamFriends friends)
    {
        friends.SetPersonaState(EPersonaState.Online);

        ClientMsgProtobuf<CMsgClientGamesPlayed> message = new(EMsg.ClientGamesPlayed);

        message.Body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed
        {
            game_id = new GameID(_appId),
        });

        client.Send(message);
        _logger.Information("Now shown in-game: {AppId}", _appId);
    }

    public void ClearPresence(SteamClient client, SteamFriends friends)
    {
        friends.SetPersonaState(EPersonaState.Snooze);
        client.Send(new ClientMsgProtobuf<CMsgClientGamesPlayed>(EMsg.ClientGamesPlayed));
        _logger.Information("Presence paused (humanized break)");
    }
}
