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
internal sealed class UserStatsHandler : ClientMsgHandler
{
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<CMsgClientGetUserStatsResponse>>
        _pending = new();

    /// <summary>Set to trace request/response matching; null keeps the handler quiet.</summary>
    public ILogger? Logger { get; set; }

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
            ClientMsgProtobuf<CMsgClientGetUserStats> request = new(EMsg.ClientGetUserStats)
            {
                SourceJobID = Client.GetNextJobID(),
            };
            request.Body.game_id = appId;
            request.Body.steam_id_for_user = steamId.ConvertToUInt64();
            // -1 / 0: we hold no cached schema, so ask for the whole thing.
            request.Body.schema_local_version = -1;
            request.Body.crc_stats = 0;

            Logger?.Debug(
                "Requesting user stats for app {AppId} as {SteamId}", appId, steamId.ConvertToUInt64());

            Client.Send(request);

            Task finished = await Task.WhenAny(
                completion.Task,
                Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);

            return finished == completion.Task ? await completion.Task.ConfigureAwait(false) : null;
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

        Logger?.Debug(
            "User stats response: game {GameId}, result {Result}, schema {SchemaBytes} bytes, "
            + "{Blocks} achievement blocks",
            response.Body.game_id,
            response.Body.eresult,
            response.Body.schema?.Length ?? 0,
            response.Body.achievement_blocks.Count);

        if (_pending.TryRemove(response.Body.game_id, out
            TaskCompletionSource<CMsgClientGetUserStatsResponse>? completion))
        {
            completion.TrySetResult(response.Body);
            return;
        }

        // Steam answers with a packed GameID rather than the plain app id for
        // some apps. A single request is in flight per app, so the lone waiter
        // owns the response whatever id came back.
        if (_pending.Count == 1)
        {
            ulong key = _pending.Keys.First();

            if (_pending.TryRemove(key, out completion))
            {
                Logger?.Debug(
                    "Matched user stats response {GameId} to pending app {AppId}",
                    response.Body.game_id, key);
                completion.TrySetResult(response.Body);
            }
        }
    }
}
