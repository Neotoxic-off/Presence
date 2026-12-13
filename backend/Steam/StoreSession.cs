using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// One logged-on account's store calls over its Steam connection (CM unified
/// messages, no web scraping). Each call answers null, or a failed
/// <see cref="EResult"/>, when Steam does not answer OK.
/// </summary>
internal interface IStoreSession
{
    /// <summary>One page of the store's free games and DLC (<c>StoreQuery.Query</c>, only free items).</summary>
    Task<IReadOnlyList<StoreItem>?> QueryFreeItemsAsync(int start, int count);

    /// <summary>The store items of <paramref name="appIds"/> with their purchase options (<c>StoreBrowse.GetItems</c>).</summary>
    Task<IReadOnlyList<StoreItem>?> GetItemsAsync(IReadOnlyList<uint> appIds);

    /// <summary>The DLC of <paramref name="appIds"/> with their price flags (<c>StoreBrowse.GetDLCForApps</c>).</summary>
    Task<IReadOnlyList<CStoreBrowse_GetDLCForApps_Response.DLCData>?> GetDlcForAppsAsync(IReadOnlyList<uint> appIds);

    /// <summary>Every app of the account's owned-games list; DLC are left out.</summary>
    Task<IReadOnlySet<uint>?> OwnedAppsAsync();

    /// <summary>The account's store country code, e.g. FR (<c>UserAccount.GetUserCountry</c>).</summary>
    Task<string?> GetCountryAsync();

    /// <summary>Removes the account's license of one app (<c>UserAccount.CancelLicenseForApp</c>).</summary>
    Task<EResult> CancelLicenseAsync(uint appId);

    /// <summary>The packages changed since <paramref name="changeNumber"/> (<c>SteamApps.PICSGetChangesSince</c>).</summary>
    Task<PicsChanges?> GetPicsChangesAsync(uint changeNumber);

    /// <summary>
    /// Package id → its PICS product info, read with the account's access
    /// tokens (<c>PICSGetAccessTokens</c>, then <c>PICSGetProductInfo</c>).
    /// </summary>
    Task<IReadOnlyDictionary<uint, KeyValue>?> GetPackageInfoAsync(IReadOnlyList<uint> packageIds);
}

/// <param name="RequiresFullUpdate">The change number is too old for a diff: Steam lists nothing.</param>
internal sealed record PicsChanges(uint CurrentChangeNumber, bool RequiresFullUpdate, IReadOnlyList<uint> PackageIds);

/// <summary>The store sessions of the logged-on accounts.</summary>
internal interface IStoreSessions
{
    /// <summary>The account's store session: its running worker or claim-only session; null when not logged on.</summary>
    IStoreSession? FindStore(string username);
}
