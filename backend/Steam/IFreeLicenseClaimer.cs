namespace Presence.Steam;

/// <summary>Asks Steam for free licenses on one running account.</summary>
internal interface IFreeLicenseClaimer
{
    Task<FreeLicenseResult> RequestFreeLicensesAsync(
        string username,
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null);

    /// <summary>
    /// For each running account, which of <paramref name="appIds"/> are already
    /// in its library (by app, or by the free package of <paramref name="freePackages"/>).
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages);
}
