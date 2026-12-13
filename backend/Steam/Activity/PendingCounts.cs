using SteamKit2.WebUI.Internal;
using NotificationType = SteamKit2.Internal.ESteamNotificationType;
using PushedNotifications = SteamKit2.Internal.CSteamNotification_NotificationsReceived_Notification;

namespace Presence.Steam.Activity;

/// <summary>
/// What waits for the account on Steam, as counts only: the notification
/// bodies and senders are never read.
/// </summary>
internal sealed record PendingCounts(
    uint Gifts,
    uint FriendInvites,
    uint FamilyInvites,
    uint TradeOffers,
    uint Confirmations,
    uint Unread)
{
    public static PendingCounts From(CSteamNotification_GetSteamNotifications_Response response) => new(
        response.pending_gift_count,
        response.pending_friend_count,
        response.pending_family_invite_count,
        (uint)response.notifications.Count(notification =>
            !notification.read && notification.notification_type == (int)NotificationType.k_ESteamNotificationType_TradeOffer),
        (uint)Math.Max(response.confirmation_count, 0),
        response.unread_count);

    /// <summary>The counts a live push carries; the others wait for the next read.</summary>
    public PendingCounts With(PushedNotifications push) => this with
    {
        Gifts = push.pending_gift_count,
        FriendInvites = push.pending_friend_count,
        FamilyInvites = push.pending_family_invite_count,
    };
}
