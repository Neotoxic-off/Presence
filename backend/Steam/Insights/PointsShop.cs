using SteamKit2;
using SteamKit2.Internal;
using SteamKit2.WebUI.Internal;

namespace Presence.Steam.Insights;

internal sealed record PointsReport(long Balance, IReadOnlyList<FreePointsItem> FreeItems);

internal sealed record FreePointsItem(uint Defid, string Name, string Type, string? ImageUrl);

internal sealed record PointsClaimResult(IReadOnlyList<string> Claimed, string Message);

/// <summary>
/// Points Shop items that cost nothing. Points are never spent: only items
/// listed at 0 points are redeemed, each one re-read right before, and the
/// redeem itself tells Steam to expect a cost of 0. The shop is the same for
/// every account, so its free items are listed once per <see cref="ListingLifetime"/>;
/// the items each account already owns are remembered, so they are not offered again.
/// </summary>
internal sealed class PointsShop
{
    public static readonly TimeSpan ListingLifetime = TimeSpan.FromHours(6);

    // shortcut: the shop is read 20 pages deep at most; raise it if free items are missed past that.
    private const int MaxPages = 20;

    private static readonly Dictionary<int, string> ItemClassNames = new()
    {
        [(int)ECommunityItemClass.k_ECommunityItemClass_Badge] = "Badge",
        [(int)ECommunityItemClass.k_ECommunityItemClass_ProfileBackground] = "Profile background",
        [(int)ECommunityItemClass.k_ECommunityItemClass_Emoticon] = "Emoticon",
        [(int)ECommunityItemClass.k_ECommunityItemClass_ProfileModifier] = "Profile frame",
        [(int)ECommunityItemClass.k_ECommunityItemClass_Sticker] = "Sticker",
        [(int)ECommunityItemClass.k_ECommunityItemClass_ChatEffect] = "Chat effect",
        [(int)ECommunityItemClass.k_ECommunityItemClass_MiniProfileBackground] = "Mini profile background",
        [(int)ECommunityItemClass.k_ECommunityItemClass_AvatarFrame] = "Avatar frame",
        [(int)ECommunityItemClass.k_ECommunityItemClass_AnimatedAvatar] = "Animated avatar",
        [(int)ECommunityItemClass.k_ECommunityItemClass_SteamDeckKeyboardSkin] = "Steam Deck keyboard",
        [(int)ECommunityItemClass.k_ECommunityItemClass_SteamDeckStartupMovie] = "Steam Deck startup movie",
    };

    private readonly AccountIdStore _owned;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private Task<List<LoyaltyRewardDefinition>?>? _listing;
    private DateTimeOffset _listedAt;

    public PointsShop(AccountIdStore owned, TimeProvider clock)
    {
        _owned = owned;
        _clock = clock;
    }

    /// <summary>Balance and the free items the account does not own yet, or null when Steam does not answer.</summary>
    public async Task<PointsReport?> ReadAsync(ILiveAccount account)
    {
        if (await account.GetPointsBalanceAsync().ConfigureAwait(false) is not { } balance
            || await ClaimableAsync(account).ConfigureAwait(false) is not { } free)
        {
            return null;
        }

        return new PointsReport(balance, free.Select(ItemOf).ToList());
    }

    /// <summary>Redeems every free item the account does not own yet; null when Steam does not list the shop.</summary>
    public async Task<PointsClaimResult?> ClaimAsync(ILiveAccount account)
    {
        if (await ClaimableAsync(account).ConfigureAwait(false) is not { } free)
        {
            return null;
        }

        List<string> claimed = [];
        List<string> problems = [];
        List<ulong> owned = [];

        foreach (LoyaltyRewardDefinition item in free)
        {
            EResult result = await RedeemAsync(account, item).ConfigureAwait(false);

            if (result is EResult.OK or EResult.DuplicateRequest)
            {
                // DuplicateRequest is Steam saying the account already owns the item.
                owned.Add(item.defid);
            }

            if (result == EResult.OK)
            {
                claimed.Add(NameOf(item));
            }
            else if (result != EResult.DuplicateRequest)
            {
                problems.Add($"{NameOf(item)} — {ReasonOf(result)}");
            }
        }

        if (owned.Count > 0)
        {
            await _owned.AddAsync(account.Username, owned).ConfigureAwait(false);
        }

        return new PointsClaimResult(claimed, MessageOf(claimed, problems, owned.Count - claimed.Count));
    }

    /// <summary>A community item (never a bundle) that is active, available now and listed at 0 points.</summary>
    public static bool IsFree(LoyaltyRewardDefinition item, DateTimeOffset now)
    {
        long seconds = now.ToUnixTimeSeconds();

        return item.point_cost == 0
            && !IsBundle(item)
            && item.active
            && item.timestamp_available <= seconds
            && (item.timestamp_available_end == 0 || item.timestamp_available_end > seconds);
    }

    public static FreePointsItem ItemOf(LoyaltyRewardDefinition item)
    {
        string? image = item.community_item_data?.item_image_large is { Length: > 0 } large
            ? large
            : item.community_item_data?.item_image_small;

        return new FreePointsItem(
            item.defid,
            NameOf(item),
            ItemClassNames.GetValueOrDefault(item.community_item_class, "Item"),
            string.IsNullOrEmpty(image)
                ? null
                : $"https://cdn.akamai.steamstatic.com/steamcommunity/public/images/items/{item.appid}/{Uri.EscapeDataString(image)}");
    }

    /// <summary>
    /// Bundles (the sales' "Auto-Generated Bundle") list at 0 points because their price is
    /// the sum of their items less a discount; Steam answers InvalidState to their redeem.
    /// </summary>
    private static bool IsBundle(LoyaltyRewardDefinition item) =>
        item.bundle_defids.Count > 0
        || item.bundle_discount > 0
        || item.community_item_class == (int)ECommunityItemClass.k_ECommunityItemClass_Invalid;

    private async Task<List<LoyaltyRewardDefinition>?> ClaimableAsync(ILiveAccount account)
    {
        if (await ListingAsync(account).ConfigureAwait(false) is not { } listing)
        {
            return null;
        }

        DateTimeOffset now = _clock.GetUtcNow();
        IReadOnlySet<ulong> owned = _owned.Get(account.Username) ?? new HashSet<ulong>();
        return listing.Where(item => IsFree(item, now) && !owned.Contains(item.defid)).ToList();
    }

    /// <summary>
    /// The shop's free items, read through <paramref name="account"/> when the last listing is
    /// older than <see cref="ListingLifetime"/>. Callers at the same time share one read; a
    /// read Steam did not answer is not kept.
    /// </summary>
    private async Task<List<LoyaltyRewardDefinition>?> ListingAsync(ILiveAccount account)
    {
        Task<List<LoyaltyRewardDefinition>?> listing;

        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();

            if (_listing is null || now - _listedAt >= ListingLifetime)
            {
                _listing = ListFreeAsync(account, now);
                _listedAt = now;
            }

            listing = _listing;
        }

        List<LoyaltyRewardDefinition>? free = await listing.ConfigureAwait(false);

        if (free is null)
        {
            lock (_gate)
            {
                _listing = _listing == listing ? null : _listing;
            }
        }

        return free;
    }

    // shortcut: an item that becomes free later than the listing shows at the next one, at most
    // ListingLifetime later; list future items too if a short giveaway is ever missed.
    private static async Task<List<LoyaltyRewardDefinition>?> ListFreeAsync(ILiveAccount account, DateTimeOffset now)
    {
        List<LoyaltyRewardDefinition> free = [];
        string? cursor = null;

        for (int page = 0; page < MaxPages; page++)
        {
            if (await account.QueryRewardItemsAsync(cursor, []).ConfigureAwait(false) is not { } response)
            {
                return page == 0 ? null : free;
            }

            free.AddRange(response.definitions.Where(item => IsFree(item, now)));

            if (string.IsNullOrEmpty(response.next_cursor) || response.next_cursor == cursor)
            {
                break;
            }

            cursor = response.next_cursor;
        }

        return free;
    }

    /// <summary>Redeems the item when Steam still lists it at 0 points; NoMatch or InsufficientFunds otherwise.</summary>
    private static async Task<EResult> RedeemAsync(ILiveAccount account, LoyaltyRewardDefinition item) =>
        await CurrentCostAsync(account, item.defid).ConfigureAwait(false) switch
        {
            null => EResult.NoMatch,
            0 => await account.RedeemFreeItemAsync(item.defid).ConfigureAwait(false),
            _ => EResult.InsufficientFunds,
        };

    /// <summary>The item's cost as Steam lists it right now, null when it is gone.</summary>
    private static async Task<long?> CurrentCostAsync(ILiveAccount account, uint definitionId) =>
        (await account.QueryRewardItemsAsync(null, [definitionId]).ConfigureAwait(false))?
            .definitions
            .FirstOrDefault(item => item.defid == definitionId)?
            .point_cost;

    private static string ReasonOf(EResult result) => result switch
    {
        EResult.NoMatch => "no longer listed",
        EResult.InsufficientFunds => "costs points now, skipped",
        EResult.InvalidState => "Steam does not let it be redeemed (InvalidState)",
        EResult.Expired => "no longer offered",
        EResult.AccessDenied => "not available to this account",
        EResult.RateLimitExceeded => "Steam is rate-limiting, try again later",
        EResult.Timeout or EResult.ServiceUnavailable or EResult.Busy => "Steam did not answer, try again later",
        _ => $"Steam answered {result}",
    };

    private static string NameOf(LoyaltyRewardDefinition item) =>
        new[] { item.community_item_data?.item_title, item.community_item_data?.item_name, item.internal_description }
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
        ?? $"Item {item.defid}";

    private static string MessageOf(List<string> claimed, List<string> problems, int alreadyOwned)
    {
        string summary = claimed.Count > 0 ? $"Claimed {claimed.Count} free item(s)"
            : problems.Count > 0 ? "Nothing claimed"
            : alreadyOwned > 0 ? "The account already owns every free item"
            : "No free Points Shop item right now";

        return problems.Count == 0 ? summary : $"{summary} — {string.Join("; ", problems)}";
    }
}
