using System.Diagnostics.CodeAnalysis;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam.Activity;

/// <summary>
/// Turns the ClientItemAnnouncements message (count of unseen inventory items,
/// pushed when one arrives) into a callback. SteamKit parses the message type
/// but ships no handler for it.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Parses a message of a live Steam CM session, which tests cannot open.")]
internal sealed class ItemAnnouncementHandler : ClientMsgHandler
{
    internal sealed class NewItemsCallback(uint count) : CallbackMsg
    {
        /// <summary>Items the account has not looked at yet.</summary>
        public uint Count { get; } = count;
    }

    public override void HandleMsg(IPacketMsg packetMsg)
    {
        if (packetMsg.MsgType != EMsg.ClientItemAnnouncements)
        {
            return;
        }

        ClientMsgProtobuf<CMsgClientItemAnnouncements> message = new(packetMsg);
        Client.PostCallback(new NewItemsCallback(message.Body.count_new_items));
    }
}
