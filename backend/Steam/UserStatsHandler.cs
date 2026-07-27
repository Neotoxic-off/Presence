using System.Collections.Concurrent;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// Asks Steam for the logged-on account's stats of one app over the existing
/// client session — the same call the real client makes when a game starts.
/// SteamKit ships no handler for it, so the raw message is sent here and
/// responses are matched back on their game id (Steam echoes no job id).
/// </summary>
public sealed class UserStatsHandler : ClientMsgHandler
{
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<CMsgClientGetUserStatsResponse>>
        _pending = new();

    /// <summary>Null when Steam stays silent within <paramref name="timeout"/>.</summary>
    public async Task<CMsgClientGetUserStatsResponse?> GetUserStatsAsync(
        uint appId,
        SteamID steamId,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        TaskCompletionSource<CMsgClientGetUserStatsResponse> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        _pending[appId] = completion;

        try
        {
            ClientMsgProtobuf<CMsgClientGetUserStats> request = new(EMsg.ClientGetUserStats);
            request.Body.game_id = appId;
            request.Body.steam_id_for_user = steamId.ConvertToUInt64();
            // -1 / 0: we hold no cached schema, so send the whole thing.
            request.Body.schema_local_version = -1;
            request.Body.crc_stats = 0;

            Client.Send(request);

            Task finished = await Task.WhenAny(
                completion.Task,
                Task.Delay(timeout, cancellationToken));

            return finished == completion.Task ? await completion.Task : null;
        }
        finally
        {
            _pending.TryRemove(appId, out _);
        }
    }

    public override void HandleMsg(IPacketMsg packetMsg)
    {
        if (packetMsg.MsgType != EMsg.ClientGetUserStatsResponse)
        {
            return;
        }

        ClientMsgProtobuf<CMsgClientGetUserStatsResponse> response = new(packetMsg);

        if (_pending.TryRemove(response.Body.game_id, out
            TaskCompletionSource<CMsgClientGetUserStatsResponse>? completion))
        {
            completion.TrySetResult(response.Body);
        }
    }
}
