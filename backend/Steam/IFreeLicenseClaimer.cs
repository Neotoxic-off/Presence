namespace Presence.Steam;

/// <summary>Asks Steam for free licenses on one running account.</summary>
internal interface IFreeLicenseClaimer
{
    /// <summary>Accounts with a live worker right now — the ones a claim can reach.</summary>
    IReadOnlyList<string> RunningUsernames { get; }

    Task<FreeLicenseResult> RequestFreeLicensesAsync(
        string username,
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null);

    /// <summary>
    /// For each running account, which of <paramref name="appIds"/> are already
    /// in its library (by app, or by the free package of <paramref name="freePackages"/>).
    /// An account whose library could not be read is left out: its ownership is unknown.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages);
}
