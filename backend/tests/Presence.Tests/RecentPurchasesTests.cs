using System.Globalization;
using Presence.Steam;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>Games bought within Steam's 14-day refund window, read from the account's paid licenses.</summary>
public sealed class RecentPurchasesTests
{
    private readonly ManualClock _clock = new();
    private readonly FakeStoreSession _store = new();
    private readonly RecentPurchases _purchases;

    public RecentPurchasesTests() => _purchases = new RecentPurchases(_clock);

    [Fact]
    public async Task UpdateAsync_GivesEachAppOfARecentPackageTheEndOfItsWindow()
    {
        _store.Packages = new Dictionary<uint, KeyValue> { [10] = Package(440, 441), [20] = Package(570) };

        await _purchases.UpdateAsync(
            [new PaidLicense(10, ManualClock.Start.AddDays(-3)), new PaidLicense(20, ManualClock.Start.AddDays(-14))],
            _store);

        Assert.Equal(
            new Dictionary<uint, DateTimeOffset> { [440] = ManualClock.Start.AddDays(11), [441] = ManualClock.Start.AddDays(11) },
            _purchases.RefundableUntil);
        Assert.Equal([10u], Assert.Single(_store.PackageCalls));
    }

    [Fact]
    public async Task UpdateAsync_WhenSteamDoesNotAnswer_KeepsTheLastList()
    {
        _store.Packages = new Dictionary<uint, KeyValue> { [10] = Package(440) };
        await _purchases.UpdateAsync([new PaidLicense(10, ManualClock.Start)], _store);
        _store.Packages = null;

        await _purchases.UpdateAsync([new PaidLicense(10, ManualClock.Start)], _store);

        Assert.Equal([440u], _purchases.RefundableUntil.Keys);
    }

    [Fact]
    public async Task UpdateAsync_WithoutARecentLicense_EmptiesTheListWithoutAskingSteam()
    {
        _store.Packages = new Dictionary<uint, KeyValue> { [10] = Package(440) };
        await _purchases.UpdateAsync([new PaidLicense(10, ManualClock.Start)], _store);
        _clock.Advance(RecentPurchases.RefundWindow);

        await _purchases.UpdateAsync([new PaidLicense(10, ManualClock.Start)], _store);

        Assert.Equal((0, 1), (_purchases.RefundableUntil.Count, _store.PackageCalls.Count));
    }

    [Theory]
    [InlineData(EPaymentMethod.CreditCard, true)]
    [InlineData(EPaymentMethod.Wallet, true)]
    [InlineData(EPaymentMethod.Complimentary, false)]
    [InlineData(EPaymentMethod.ActivationCode, false)]
    [InlineData(EPaymentMethod.None, false)]
    public void IsPaid_CountsMoneyOnly(EPaymentMethod method, bool expected) =>
        Assert.Equal(expected, RecentPurchases.IsPaid(method));

    private static KeyValue Package(params uint[] appIds)
    {
        KeyValue package = new("package");
        KeyValue apps = new("appids");
        apps.Children.AddRange(appIds.Select((appId, index) =>
            new KeyValue(index.ToString(CultureInfo.InvariantCulture), appId.ToString(CultureInfo.InvariantCulture))));
        package.Children.Add(apps);
        return package;
    }
}
