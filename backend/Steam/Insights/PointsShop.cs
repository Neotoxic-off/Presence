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
/// redeem itself tells Steam to expect a cost of 0.
/// </summary>
internal static class PointsShop
{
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

    /// <summary>Balance and free items, or null when Steam does not answer.</summary>
    public static async Task<PointsReport?> ReadAsync(ILiveAccount account, DateTimeOffset now)
    {
        if (await account.GetPointsBalanceAsync().ConfigureAwait(false) is not { } balance
            || await ListFreeAsync(account, now).ConfigureAwait(false) is not { } free)
        {
            return null;
        }

        return new PointsReport(balance, free.Select(ItemOf).ToList());
    }

    /// <summary>Redeems every free item; null when Steam does not list the shop.</summary>
    public static async Task<PointsClaimResult?> ClaimAsync(ILiveAccount account, DateTimeOffset now)
    {
        if (await ListFreeAsync(account, now).ConfigureAwait(false) is not { } free)
        {
            return null;
        }

        List<string> claimed = [];
        List<string> problems = [];

        foreach (LoyaltyRewardDefinition item in free)
        {
            string name = NameOf(item);
            long? cost = await CurrentCostAsync(account, item.defid).ConfigureAwait(false);

            if (cost != 0)
            {
                problems.Add(cost is null ? $"{name} — no longer listed" : $"{name} — costs {cost} points now, skipped");
                continue;
            }

            EResult result = await account.RedeemFreeItemAsync(item.defid).ConfigureAwait(false);

            if (result == EResult.OK)
            {
                claimed.Add(name);
            }
            else
            {
                problems.Add($"{name} — Steam answered {result}");
            }
        }

        return new PointsClaimResult(claimed, MessageOf(claimed, problems));
    }

    public static bool IsFree(LoyaltyRewardDefinition item, DateTimeOffset now)
    {
        long seconds = now.ToUnixTimeSeconds();

        return item.point_cost == 0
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

    /// <summary>The item's cost as Steam lists it right now, null when it is gone.</summary>
    private static async Task<long?> CurrentCostAsync(ILiveAccount account, uint definitionId) =>
        (await account.QueryRewardItemsAsync(null, [definitionId]).ConfigureAwait(false))?
            .definitions
            .FirstOrDefault(item => item.defid == definitionId)?
            .point_cost;

    private static string NameOf(LoyaltyRewardDefinition item) =>
        new[] { item.community_item_data?.item_title, item.community_item_data?.item_name, item.internal_description }
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
        ?? $"Item {item.defid}";

    private static string MessageOf(List<string> claimed, List<string> problems)
    {
        string summary = claimed.Count > 0
            ? $"Claimed {claimed.Count} free item(s)"
            : problems.Count > 0 ? "Nothing claimed" : "No free Points Shop item right now";

        return problems.Count == 0 ? summary : $"{summary} — {string.Join("; ", problems)}";
    }
}
