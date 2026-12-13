using Presence.Notifications;
using Presence.Steam.Activity;
using Presence.Steam.Insights;
using Serilog.Core;
using Xunit;
using NotificationType = SteamKit2.Internal.ESteamNotificationType;

namespace Presence.Tests;

public sealed class SteamBellWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-bell-").FullName;
    private readonly FakeAccountActivities _accounts = new();
    private readonly FakeAccountActivity _alice = new();

    public SteamBellWatcherTests() => _accounts.Live["alice"] = _alice;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string StorePath => Path.Combine(_directory, "seen.json");

    private SteamBellWatcher NewWatcher() => new(_accounts, new AccountIdStore(StorePath, Logger.None), Logger.None);

    private static SteamNotice Notice(ulong id, NotificationType type = NotificationType.k_ESteamNotificationType_Gift) => new(id, (int)type);

    [Fact]
    public async Task TickAsync_FirstReadOfAnAccount_RemembersSilently()
    {
        _alice.Notices = [Notice(1), Notice(2)];

        await NewWatcher().TickAsync();

        Assert.Empty(_alice.Notifications);
        Assert.Equal([1ul, 2ul], new AccountIdStore(StorePath, Logger.None).Get("alice")?.Order());
    }

    [Fact]
    public async Task TickAsync_NewNotification_NotifiesOnceWithItsSteamPage()
    {
        SteamBellWatcher watcher = NewWatcher();
        _alice.Notices = [Notice(1)];
        await watcher.TickAsync();
        _alice.Notices = [Notice(1), Notice(2, NotificationType.k_ESteamNotificationType_TradeOffer)];

        await watcher.TickAsync();
        await watcher.TickAsync();

        Assert.Equal(
            [("New trade offer", "A trade offer is waiting.", DiscordNotifier.Orange, null)],
            _alice.Notifications);
        Assert.Equal(["https://steamcommunity.com/my/tradeoffers"], _alice.NotificationUrls);
    }

    [Fact]
    public async Task TickAsync_AfterARestart_DoesNotRepeatSeenNotifications()
    {
        _alice.Notices = [Notice(1)];
        await NewWatcher().TickAsync();
        _alice.Notices = [Notice(1), Notice(2)];

        await NewWatcher().TickAsync();
        await NewWatcher().TickAsync();

        Assert.Equal("Gift received", Assert.Single(_alice.Notifications).Title);
    }

    [Fact]
    public async Task TickAsync_TypeWithoutABellItem_IsRememberedButNotNotified()
    {
        SteamBellWatcher watcher = NewWatcher();
        _alice.Notices = [];
        await watcher.TickAsync();
        _alice.Notices = [Notice(5, NotificationType.k_ESteamNotificationType_ChatMsg)];

        await watcher.TickAsync();

        Assert.Empty(_alice.Notifications);
        Assert.Contains(5ul, new AccountIdStore(StorePath, Logger.None).Get("alice") ?? new HashSet<ulong>());
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task TickAsync_NewItemNotice_IsSkippedOnlyWhileFarmingCards(bool farming, int expected)
    {
        SteamBellWatcher watcher = NewWatcher();
        _alice.Notices = [];
        await watcher.TickAsync();
        _alice.FarmingCards = farming;
        _alice.Notices = [Notice(7, NotificationType.k_ESteamNotificationType_Item)];

        await watcher.TickAsync();

        Assert.Equal(expected, _alice.Notifications.Count);
    }

    [Fact]
    public async Task TickAsync_WhileFarmingCards_StillNotifiesGiftsAndTrades()
    {
        SteamBellWatcher watcher = NewWatcher();
        _alice.Notices = [];
        await watcher.TickAsync();
        _alice.FarmingCards = true;
        _alice.Notices =
        [
            Notice(7, NotificationType.k_ESteamNotificationType_Item),
            Notice(8, NotificationType.k_ESteamNotificationType_Gift),
            Notice(9, NotificationType.k_ESteamNotificationType_TradeOffer),
        ];

        await watcher.TickAsync();

        Assert.Equal(["Gift received", "New trade offer"], _alice.Notifications.Select(notification => notification.Title));
    }

    [Fact]
    public async Task TickAsync_Burst_NotifiesAtMostTheCap()
    {
        SteamBellWatcher watcher = NewWatcher();
        _alice.Notices = [];
        await watcher.TickAsync();
        _alice.Notices = [.. Enumerable.Range(1, SteamBellWatcher.MaxPerTick + 5).Select(id => Notice((ulong)id))];

        await watcher.TickAsync();

        Assert.Equal(SteamBellWatcher.MaxPerTick, _alice.Notifications.Count);
    }

    [Fact]
    public async Task TickAsync_ManyIds_KeepsOnlyTheNewestRemembered()
    {
        _alice.Notices = [.. Enumerable.Range(1, SteamBellWatcher.MaxRemembered + 3).Select(id => Notice((ulong)id))];

        await NewWatcher().TickAsync();

        IReadOnlySet<ulong>? remembered = new AccountIdStore(StorePath, Logger.None).Get("alice");
        Assert.Equal(SteamBellWatcher.MaxRemembered, remembered?.Count);
        Assert.DoesNotContain(3ul, remembered ?? new HashSet<ulong>());
    }

    [Fact]
    public async Task TickAsync_SteamDoesNotAnswer_RemembersNothing()
    {
        _alice.Notices = null;

        await NewWatcher().TickAsync();

        Assert.Null(new AccountIdStore(StorePath, Logger.None).Get("alice"));
    }

    [Fact]
    public async Task TickAsync_AccountNotLoggedOn_IsSkipped()
    {
        SteamBellWatcher watcher = new(new StoppedAccounts(), new AccountIdStore(StorePath, Logger.None), Logger.None);

        await watcher.TickAsync();

        Assert.False(File.Exists(StorePath));
    }

    [Theory]
    [InlineData(NotificationType.k_ESteamNotificationType_Gift, "Gift received", "https://steamcommunity.com/my/inventory/#pending_gifts")]
    [InlineData(NotificationType.k_ESteamNotificationType_Comment, "New comment", "https://steamcommunity.com/my/commentnotifications")]
    [InlineData(NotificationType.k_ESteamNotificationType_Item, "New inventory item", "https://steamcommunity.com/my/inventory")]
    [InlineData(NotificationType.k_ESteamNotificationType_FriendInvite, "Friend invite", "https://steamcommunity.com/my/friends/pending")]
    [InlineData(NotificationType.k_ESteamNotificationType_MajorSale, "Steam sale", "https://store.steampowered.com")]
    [InlineData(NotificationType.k_ESteamNotificationType_Wishlist, "Wishlist item on sale", "https://store.steampowered.com/wishlist")]
    [InlineData(NotificationType.k_ESteamNotificationType_HelpRequest, "Steam Support reply", "https://help.steampowered.com")]
    [InlineData(NotificationType.k_ESteamNotificationType_FamilyInvite, "Family invite", "https://store.steampowered.com/account/familymanagement")]
    [InlineData(NotificationType.k_ESteamNotificationType_FamilyPurchaseRequest, "Family request", "https://store.steampowered.com/account/familymanagement")]
    [InlineData(NotificationType.k_ESteamNotificationType_ParentalFeatureAccessRequest, "Family request", "https://store.steampowered.com/account/familymanagement")]
    [InlineData(NotificationType.k_ESteamNotificationType_ParentalPlaytimeRequest, "Family request", "https://store.steampowered.com/account/familymanagement")]
    [InlineData(NotificationType.k_ESteamNotificationType_MobileConfirmation, "Confirmation pending", null)]
    [InlineData(NotificationType.k_ESteamNotificationType_General, "Steam notification", null)]
    public void ItemOf_KnownType_HasAPlainTitleAndItsPage(NotificationType type, string title, string? url)
    {
        SteamBellItem? item = SteamBellWatcher.ItemOf((int)type);

        Assert.Equal(title, item?.Title);
        Assert.Equal(url, item?.Url);
    }

    [Theory]
    [InlineData(NotificationType.k_ESteamNotificationType_ChatMsg)]
    [InlineData(NotificationType.k_ESteamNotificationType_Invalid)]
    [InlineData(NotificationType.k_ESteamNotificationType_PartnerEvent)]
    public void ItemOf_OtherType_IsNull(NotificationType type) => Assert.Null(SteamBellWatcher.ItemOf((int)type));

    private sealed class StoppedAccounts : IAccountActivities
    {
        public IReadOnlyList<string> RunningUsernames => ["alice"];

        public IAccountActivity? FindActivity(string username) => null;
    }
}
