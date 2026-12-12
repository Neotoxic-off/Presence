using Presence.Steam.Insights;
using SteamKit2;
using SteamKit2.WebUI.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>Points are never spent: only items listed and re-read at 0 points are redeemed.</summary>
public sealed class PointsShopTests
{
    private static readonly DateTimeOffset Now = ManualClock.Start;
    private static readonly uint NowSeconds = (uint)Now.ToUnixTimeSeconds();

    private readonly FakeLiveAccount _account = new();

    [Theory]
    [InlineData(0L, true, 0u, 0u, true)]
    [InlineData(1L, true, 0u, 0u, false)]
    [InlineData(0L, false, 0u, 0u, false)]
    [InlineData(0L, true, 1u, 0u, false)]
    [InlineData(0L, true, 0u, 1u, false)]
    [InlineData(0L, true, 0u, 2u, true)]
    public void IsFree_OnlyActiveZeroCostItemsAvailableNow(
        long cost,
        bool active,
        uint startsIn,
        uint endsIn,
        bool expected)
    {
        LoyaltyRewardDefinition item = FakeLiveAccount.ShopItem(1, cost, "Sticker");
        item.active = active;
        item.timestamp_available = startsIn == 0 ? 0 : NowSeconds + startsIn;
        item.timestamp_available_end = endsIn switch { 0 => 0, 1 => NowSeconds, _ => NowSeconds + endsIn };

        Assert.Equal(expected, PointsShop.IsFree(item, Now));
    }

    [Fact]
    public void ItemOf_FallsBackToTheItemNameAndNoImage()
    {
        LoyaltyRewardDefinition item = FakeLiveAccount.ShopItem(5, 0, string.Empty);
        item.community_item_data = new LoyaltyRewardDefinition_CommunityItemData { item_name = "Winter sticker" };
        item.community_item_class = 99;

        Assert.Equal(new FreePointsItem(5, "Winter sticker", "Item", null), PointsShop.ItemOf(item));
    }

    [Fact]
    public async Task ClaimAsync_ItemNowCostingPoints_IsSkippedNotRedeemed()
    {
        _account.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Sticker")];
        _account.CurrentCosts[1] = 100;

        PointsClaimResult? result = await PointsShop.ClaimAsync(_account, Now);

        Assert.Empty(_account.Redeemed);
        Assert.Equal("Nothing claimed — Sticker — costs 100 points now, skipped", result?.Message);
    }

    [Fact]
    public async Task ClaimAsync_SteamRefusesTheRedeem_SaysWhy()
    {
        _account.ShopItems = [FakeLiveAccount.ShopItem(1, 0, "Sticker")];
        _account.RedeemResult = EResult.DuplicateRequest;

        PointsClaimResult? result = await PointsShop.ClaimAsync(_account, Now);

        Assert.Empty(result?.Claimed ?? ["unexpected"]);
        Assert.Equal("Nothing claimed — Sticker — Steam answered DuplicateRequest", result?.Message);
    }

    [Fact]
    public async Task ClaimAsync_NothingFree_SaysSo()
    {
        _account.ShopItems = [FakeLiveAccount.ShopItem(1, 300, "Sticker")];

        PointsClaimResult? result = await PointsShop.ClaimAsync(_account, Now);

        Assert.Equal("No free Points Shop item right now", result?.Message);
        Assert.Empty(_account.Redeemed);
    }

    [Fact]
    public async Task ClaimAsync_SteamSilent_ReturnsNull() =>
        Assert.Null(await PointsShop.ClaimAsync(_account, Now));

    [Fact]
    public async Task ReadAsync_BalanceUnknown_ReturnsNull()
    {
        _account.ShopItems = [];

        Assert.Null(await PointsShop.ReadAsync(_account, Now));
    }
}
