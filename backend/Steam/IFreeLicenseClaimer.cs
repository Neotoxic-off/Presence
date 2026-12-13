namespace Presence.Steam;

/// <summary>Asks Steam for free licenses on one account, running or stopped.</summary>
internal interface IFreeLicenseClaimer
{
    /// <summary>Accounts with a live worker right now.</summary>
    IReadOnlyList<string> RunningUsernames { get; }

    Task<FreeLicenseResult> RequestFreeLicensesAsync(
        string username,
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null);

    /// <summary>
    /// For each account, which of <paramref name="appIds"/> are already in its
    /// library (by app, or by the free package of <paramref name="freePackages"/>):
    /// read from its live session, else from the last library read of a stopped
    /// one. An account whose library was never read for every id is left out:
    /// its ownership is unknown.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<uint>>> OwnedAppsAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages);

    /// <summary>
    /// Which of <paramref name="appIds"/> the account owned at its last library
    /// read, without asking Steam; null when an id was never read.
    /// </summary>
    IReadOnlyList<uint>? KnownOwnedAmong(string username, IReadOnlyList<uint> appIds);

    /// <summary>Apps the owner removed from the account after Presence added them: never claimed again.</summary>
    IReadOnlyCollection<uint> RemovedByOwner(string username);

    /// <summary>
    /// Spends up to <paramref name="wanted"/> of the account's hourly license
    /// requests, shared by every claim path; answers how many may go out now.
    /// </summary>
    int TakeLicenseRequests(string username, int wanted);

    /// <summary>
    /// Runs <paramref name="claim"/> while the account has a session: its live
    /// worker, or a short claim-only session when it is stopped. A stopped
    /// account that cannot log on comes back as a failed result with the reason.
    /// </summary>
    Task<FreeLicenseResult> WithClaimSessionAsync(
        string username,
        Func<Task<FreeLicenseResult>> claim,
        CancellationToken cancellationToken);
}
