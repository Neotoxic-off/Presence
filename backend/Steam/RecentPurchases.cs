using SteamKit2;

namespace Presence.Steam;

/// <summary>A license the account paid for, and when it got it.</summary>
internal sealed record PaidLicense(uint PackageId, DateTimeOffset CreatedAt);

/// <summary>
/// The games this account bought within Steam's refund window. Steam refunds
/// a game asked back within 14 days of purchase and played under 2 hours, so
/// idling one past 2 hours ends that: the UI warns (it does not stop it).
/// </summary>
internal sealed class RecentPurchases(TimeProvider clock)
{
    public static readonly TimeSpan RefundWindow = TimeSpan.FromDays(14);

    /// <summary>Licenses that cost nothing, or not through Steam: Steam does not refund them.</summary>
    private static readonly HashSet<EPaymentMethod> Unpaid =
    [
        EPaymentMethod.None,
        EPaymentMethod.ActivationCode,
        EPaymentMethod.GuestPass,
        EPaymentMethod.HardwarePromo,
        EPaymentMethod.Valve,
        EPaymentMethod.MasterComp,
        EPaymentMethod.Promotional,
        EPaymentMethod.OEMTicket,
        EPaymentMethod.Complimentary,
    ];

    private volatile IReadOnlyDictionary<uint, DateTimeOffset> _refundableUntil = new Dictionary<uint, DateTimeOffset>();

    /// <summary>App id → the end of its refund window, for the apps bought within it.</summary>
    public IReadOnlyDictionary<uint, DateTimeOffset> RefundableUntil => _refundableUntil;

    public static bool IsPaid(EPaymentMethod method) => !Unpaid.Contains(method);

    /// <summary>
    /// Asks Steam which apps the paid licenses still inside the window hold.
    /// When Steam does not answer, the previous list stays.
    /// </summary>
    public async Task UpdateAsync(IReadOnlyList<PaidLicense> licenses, IStoreSession store)
    {
        DateTimeOffset now = clock.GetUtcNow();
        var recent = licenses
            .Where(license => now - license.CreatedAt < RefundWindow)
            .GroupBy(license => license.PackageId)
            .ToDictionary(group => group.Key, group => group.Max(license => license.CreatedAt));

        if (recent.Count == 0)
        {
            _refundableUntil = new Dictionary<uint, DateTimeOffset>();
            return;
        }

        if (await store.GetPackageInfoAsync([.. recent.Keys]).ConfigureAwait(false) is not { } packages)
        {
            return;
        }

        _refundableUntil = packages
            .SelectMany(package => AppIdsOf(package.Value).Select(appId => (AppId: appId, Until: recent[package.Key] + RefundWindow)))
            .GroupBy(app => app.AppId)
            .ToDictionary(group => group.Key, group => group.Max(app => app.Until));
    }

    private static IEnumerable<uint> AppIdsOf(KeyValue package) =>
        package["appids"].Children.Select(app => app.AsUnsignedInteger()).Where(appId => appId > 0);
}
