using Presence.Steam.Activity;
using SteamKit2.WebUI.Internal;
using Xunit;
using NotificationType = SteamKit2.Internal.ESteamNotificationType;
using PushedNotifications = SteamKit2.Internal.CSteamNotification_NotificationsReceived_Notification;

namespace Presence.Tests;

public sealed class PendingCountsTests
{
    private static SteamNotificationData Notification(NotificationType type, bool read = false) =>
        new() { notification_type = (int)type, read = read, body_data = "{\"sender\":\"private\"}" };

    [Fact]
    public void From_SteamCounts_MapsEveryCountAndOnlyUnreadTradeOffers()
    {
        CSteamNotification_GetSteamNotifications_Response response = new()
        {
            pending_gift_count = 1,
            pending_friend_count = 2,
            pending_family_invite_count = 3,
            confirmation_count = 4,
            unread_count = 5,
        };
        response.notifications.AddRange([
            Notification(NotificationType.k_ESteamNotificationType_TradeOffer),
            Notification(NotificationType.k_ESteamNotificationType_TradeOffer),
            Notification(NotificationType.k_ESteamNotificationType_TradeOffer, read: true),
            Notification(NotificationType.k_ESteamNotificationType_Gift),
        ]);

        Assert.Equal(new PendingCounts(1, 2, 3, 2, 4, 5), PendingCounts.From(response));
    }

    [Fact]
    public void From_NegativeConfirmationCount_IsZero() =>
        Assert.Equal(0u, PendingCounts.From(new CSteamNotification_GetSteamNotifications_Response { confirmation_count = -1 }).Confirmations);

    [Fact]
    public void With_LivePush_ReplacesItsCountsAndKeepsTheOthers()
    {
        PendingCounts counts = new(1, 1, 1, 7, 8, 9);

        PendingCounts pushed = counts.With(new PushedNotifications
        {
            pending_gift_count = 4,
            pending_friend_count = 5,
            pending_family_invite_count = 6,
        });

        Assert.Equal(new PendingCounts(4, 5, 6, 7, 8, 9), pushed);
    }
}
