namespace Presence.Steam;

/// <summary>Asks Steam for free licenses on one running account.</summary>
internal interface IFreeLicenseClaimer
{
    Task<FreeLicenseResult> RequestFreeLicensesAsync(
        string username,
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null);
}
