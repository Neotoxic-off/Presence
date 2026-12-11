using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// Turns the ClientIsLimitedAccount message Steam pushes after logon into a
/// callback. SteamKit parses the message type but ships no handler for it.
/// </summary>
internal sealed class LimitedAccountHandler : ClientMsgHandler
{
    internal sealed class LimitedAccountCallback(bool isLimited) : CallbackMsg
    {
        /// <summary>True for an account that never spent the $5 that lifts Steam's limits.</summary>
        public bool IsLimited { get; } = isLimited;
    }

    public override void HandleMsg(IPacketMsg packetMsg)
    {
        if (packetMsg.MsgType != EMsg.ClientIsLimitedAccount)
        {
            return;
        }

        ClientMsgProtobuf<CMsgClientIsLimitedAccount> message = new(packetMsg);
        Client.PostCallback(new LimitedAccountCallback(message.Body.bis_limited_account));
    }
}
