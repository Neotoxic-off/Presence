using Presence.Steam;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Tests;

/// <summary>A logged-on account's store whose answers each test sets, recording what was asked.</summary>
internal sealed class FakeStoreSession : IStoreSession
{
    /// <summary>Free-items query pages answered in order; past the last one, or when null, Steam is silent.</summary>
    public List<IReadOnlyList<StoreItem>>? QueryPages { get; set; } = [];

    /// <summary>Every store item Steam knows; null = Steam silent.</summary>
    public List<StoreItem>? Items { get; set; } = [];

    /// <summary>Every DLC Steam knows; null = Steam silent.</summary>
    public List<CStoreBrowse_GetDLCForApps_Response.DLCData>? Dlc { get; set; } = [];

    public HashSet<uint>? Owned { get; set; } = [];

    public string? Country { get; set; } = "FR";

    public Dictionary<uint, EResult> CancelAnswers { get; } = [];

    public List<(int Start, int Count)> Queries { get; } = [];

    public List<uint[]> ItemCalls { get; } = [];

    public List<uint[]> DlcCalls { get; } = [];

    public List<uint> Cancelled { get; } = [];

    public Task<IReadOnlyList<StoreItem>?> QueryFreeItemsAsync(int start, int count)
    {
        Queries.Add((start, count));
        return Task.FromResult(QueryPages?.ElementAtOrDefault(Queries.Count - 1));
    }

    public Task<IReadOnlyList<StoreItem>?> GetItemsAsync(IReadOnlyList<uint> appIds)
    {
        ItemCalls.Add([.. appIds]);
        return Task.FromResult<IReadOnlyList<StoreItem>?>(Items?.Where(item => appIds.Contains(item.appid)).ToList());
    }

    public Task<IReadOnlyList<CStoreBrowse_GetDLCForApps_Response.DLCData>?> GetDlcForAppsAsync(IReadOnlyList<uint> appIds)
    {
        DlcCalls.Add([.. appIds]);
        return Task.FromResult<IReadOnlyList<CStoreBrowse_GetDLCForApps_Response.DLCData>?>(
            Dlc?.Where(dlc => appIds.Contains(dlc.parentappid)).ToList());
    }

    public Task<IReadOnlySet<uint>?> OwnedAppsAsync() => Task.FromResult<IReadOnlySet<uint>?>(Owned);

    public Task<string?> GetCountryAsync() => Task.FromResult(Country);

    public Task<EResult> CancelLicenseAsync(uint appId)
    {
        Cancelled.Add(appId);
        return Task.FromResult(CancelAnswers.GetValueOrDefault(appId, EResult.OK));
    }

    /// <summary>Answers to the PICS change polls, in order; past the last one Steam is silent.</summary>
    public List<PicsChanges> Changes { get; } = [];

    public List<uint> ChangesAsked { get; } = [];

    /// <summary>Package id → its PICS KeyValues; null = Steam silent.</summary>
    public Dictionary<uint, KeyValue>? Packages { get; set; } = [];

    public List<uint[]> PackageCalls { get; } = [];

    public Task<PicsChanges?> GetPicsChangesAsync(uint changeNumber)
    {
        ChangesAsked.Add(changeNumber);
        return Task.FromResult(Changes.ElementAtOrDefault(ChangesAsked.Count - 1));
    }

    public Task<IReadOnlyDictionary<uint, KeyValue>?> GetPackageInfoAsync(IReadOnlyList<uint> packageIds)
    {
        PackageCalls.Add([.. packageIds]);
        return Task.FromResult<IReadOnlyDictionary<uint, KeyValue>?>(
            Packages?.Where(package => packageIds.Contains(package.Key)).ToDictionary());
    }
}

/// <summary>Logged-on accounts by name; one absent from <see cref="Stores"/> is not logged on.</summary>
internal sealed class FakeStoreSessions : IStoreSessions
{
    public Dictionary<string, FakeStoreSession> Stores { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IStoreSession? FindStore(string username) => Stores.GetValueOrDefault(username);
}

/// <summary>
/// Grants what each test says (every requested app by default) and records
/// the requests; a claim session runs the claim at once unless <see cref="LogonFailure"/> is set.
/// </summary>
internal sealed class GrantingClaimer : IFreeLicenseClaimer
{
    public IReadOnlyList<string> RunningUsernames { get; set; } = [];

    /// <summary>Apps Steam refuses, with their reason.</summary>
    public Dictionary<uint, string> Refused { get; } = [];

    public string? LogonFailure { get; set; }

    public List<(string Username, uint[] AppIds, IReadOnlyDictionary<uint, uint>? Packages)> Requests { get; } = [];

    public Task<FreeLicenseResult> RequestFreeLicensesAsync(
        string username,
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null)
    {
        Requests.Add((username, [.. appIds], freePackages));
        uint[] granted = [.. appIds.Where(appId => !Refused.ContainsKey(appId))];
        var reasons = Refused.Where(refusal => appIds.Contains(refusal.Key)).ToDictionary();

        return Task.FromResult(new FreeLicenseResult(
            granted.Length > 0 || reasons.Count == 0,
            granted,
            $"Added {granted.Length} game(s)",
            Ungranted: [.. reasons.Keys],
            Reasons: reasons));
    }

    /// <summary>What each account owns, packages included; an account missing here is unknown.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<uint>> Owned { get; set; } = new Dictionary<string, IReadOnlyList<uint>>();

    public Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<uint>>>(
            Owned.ToDictionary(owned => owned.Key, owned => (IReadOnlyList<uint>)[.. owned.Value.Where(appIds.Contains)]));

    public IReadOnlyList<uint>? KnownOwnedAmong(string username, IReadOnlyList<uint> appIds) => null;

    public IReadOnlyCollection<uint> RemovedByOwner(string username) => [];

    public int TakeLicenseRequests(string username, int wanted) => wanted;

    public Task<FreeLicenseResult> WithClaimSessionAsync(
        string username,
        Func<Task<FreeLicenseResult>> claim,
        CancellationToken cancellationToken) =>
        LogonFailure is null ? claim() : Task.FromResult(new FreeLicenseResult(false, [], LogonFailure));
}

/// <summary>Store items and DLC entries as Steam sends them.</summary>
internal static class StoreItems
{
    public static StoreItem Game(uint appId, string name, bool isFree = false, int discount = 0, int? package = null) =>
        Item(appId, name, EStoreAppType.k_EStoreAppType_Game, isFree, discount, package);

    public static StoreItem Dlc(uint appId, string name, uint parent, bool isFree = true, int? package = null)
    {
        StoreItem item = Item(appId, name, EStoreAppType.k_EStoreAppType_DLC, isFree, 0, package);
        item.related_items = new StoreItem.RelatedItems { parent_appid = parent };
        return item;
    }

    public static StoreItem Item(uint appId, string name, EStoreAppType type, bool isFree, int discount, int? package)
    {
        StoreItem item = new() { appid = appId, success = 1, name = name, type = type, is_free = isFree };

        if (package is { } packageId || discount > 0)
        {
            item.best_purchase_option = new StoreItem.PurchaseOption
            {
                packageid = package ?? 0,
                discount_pct = discount,
                final_price_in_cents = discount == 100 || isFree ? 0 : 999,
            };
        }

        return item;
    }

    public static CStoreBrowse_GetDLCForApps_Response.DLCData DlcEntry(uint appId, uint parent, bool free = true, uint discount = 0, bool comingSoon = false) =>
        new() { appid = appId, parentappid = parent, free = free, discount = discount, coming_soon = comingSoon };
}
