using System.Diagnostics.CodeAnalysis;
using Presence.Notifications;
using Presence.Steam.Insights;
using Serilog;
using NotificationType = SteamKit2.Internal.ESteamNotificationType;

namespace Presence.Steam.Activity;

/// <summary>How one Steam notification type shows in Presence: plain title, one sentence, the Steam page.</summary>
internal sealed record SteamBellItem(string Title, string Description, string? Url, uint Color);

/// <summary>
/// Mirrors Steam's own notification bell: every new Steam notification of a
/// known type becomes one Presence notification on its account. Ids already
/// seen are kept per account (bounded) so nothing repeats after a restart; an
/// account seen for the first time is seeded silently instead of flooding.
/// Only ids and types are read, never the bodies, and nothing is marked read.
/// </summary>
internal sealed class SteamBellWatcher(IAccountActivities accounts, AccountIdStore seen, ILogger logger)
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(2);
    public const int MaxRemembered = 500;

    /// <summary>A burst after a long stop is cut here; the rest stays on Steam's own bell.</summary>
    public const int MaxPerTick = 10;

    private const string FamilyUrl = "https://store.steampowered.com/account/familymanagement";

    public static SteamBellItem? ItemOf(int type) => (NotificationType)type switch
    {
        NotificationType.k_ESteamNotificationType_Gift => new(
            "Gift received", "A gift is waiting to be accepted.", "https://steamcommunity.com/my/inventory/#pending_gifts", DiscordNotifier.Orange),
        NotificationType.k_ESteamNotificationType_Comment => new(
            "New comment", "A new comment was posted on this profile or its content.", "https://steamcommunity.com/my/commentnotifications", DiscordNotifier.Pink),
        NotificationType.k_ESteamNotificationType_Item => new(
            "New inventory item", "A new item arrived in the inventory.", "https://steamcommunity.com/my/inventory", DiscordNotifier.Pink),
        NotificationType.k_ESteamNotificationType_FriendInvite => new(
            "Friend invite", "A friend invite is waiting.", "https://steamcommunity.com/my/friends/pending", DiscordNotifier.Orange),
        NotificationType.k_ESteamNotificationType_MajorSale => new(
            "Steam sale", "A major Steam sale has started.", "https://store.steampowered.com", DiscordNotifier.Pink),
        NotificationType.k_ESteamNotificationType_Wishlist => new(
            "Wishlist item on sale", "A game on the wishlist is on sale.", "https://store.steampowered.com/wishlist", DiscordNotifier.Pink),
        NotificationType.k_ESteamNotificationType_TradeOffer => new(
            "New trade offer", "A trade offer is waiting.", "https://steamcommunity.com/my/tradeoffers", DiscordNotifier.Orange),
        NotificationType.k_ESteamNotificationType_HelpRequest => new(
            "Steam Support reply", "Steam Support answered a help request.", "https://help.steampowered.com", DiscordNotifier.Orange),
        NotificationType.k_ESteamNotificationType_FamilyInvite => new(
            "Family invite", "An invite to join a Steam family is waiting.", FamilyUrl, DiscordNotifier.Orange),
        NotificationType.k_ESteamNotificationType_FamilyPurchaseRequest
            or NotificationType.k_ESteamNotificationType_ParentalFeatureAccessRequest
            or NotificationType.k_ESteamNotificationType_ParentalPlaytimeRequest => new(
            "Family request", "A family member is asking for approval.", FamilyUrl, DiscordNotifier.Orange),
        NotificationType.k_ESteamNotificationType_MobileConfirmation => new(
            "Confirmation pending", "A confirmation is waiting in the Steam Mobile app.", null, DiscordNotifier.Orange),
        NotificationType.k_ESteamNotificationType_General => new(
            "Steam notification", "Steam sent a new notification.", null, DiscordNotifier.Pink),
        // Private messages have their own ping; the other types are not worth a notification.
        _ => null,
    };

    [ExcludeFromCodeCoverage(Justification = "Timer loop around TickAsync, which is tested.")]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TickInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await TickAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>One pass over the logged-on accounts.</summary>
    public async Task TickAsync()
    {
        foreach (string username in accounts.RunningUsernames)
        {
            if (accounts.FindActivity(username) is not { } account
                || await account.ReadNoticesAsync().ConfigureAwait(false) is not { } notices)
            {
                continue;
            }

            IReadOnlyList<SteamNotice> fresh = await FreshAsync(account.Username, notices).ConfigureAwait(false);

            IEnumerable<SteamNotice> shown = account.FarmingCards
                ? fresh.Where(notice => notice.Type != (int)NotificationType.k_ESteamNotificationType_Item)
                : fresh;

            foreach (SteamBellItem item in shown.Select(notice => ItemOf(notice.Type)).OfType<SteamBellItem>().Take(MaxPerTick))
            {
                account.Notify(item.Title, item.Description, item.Color, titleUrl: item.Url);
            }

            if (fresh.Count > 0)
            {
                logger.Debug("{Account}: {Count} new Steam notification(s)", account.Username, fresh.Count);
            }
        }
    }

    /// <summary>The notices not seen before; none on an account's first read, which only remembers them.</summary>
    private async Task<IReadOnlyList<SteamNotice>> FreshAsync(string username, IReadOnlyList<SteamNotice> notices)
    {
        IReadOnlySet<ulong>? known = seen.Get(username);
        List<SteamNotice> fresh = known is null ? [] : [.. notices.Where(notice => !known.Contains(notice.Id))];

        if (known is null || fresh.Count > 0)
        {
            IEnumerable<ulong> remembered = (known ?? new HashSet<ulong>()).Union(notices.Select(notice => notice.Id));
            await seen.SetAsync(username, remembered.OrderDescending().Take(MaxRemembered)).ConfigureAwait(false);
        }

        return fresh;
    }
}
