namespace Presence.Steam;

/// <summary>
/// What a free-license request came to, checked against the account's library:
/// apps added (and seen in the library), apps it already owned, and why each
/// other app was not added.
/// </summary>
internal sealed record LicenseClaimReport(
    IReadOnlyList<uint> Added,
    IReadOnlyList<uint> Packages,
    IReadOnlyList<uint> AlreadyOwned,
    IReadOnlyDictionary<uint, string> Failed);

/// <summary>
/// Claims free licenses one app at a time and trusts only the library: an app
/// the account already owns is never requested, and a grant counts once the
/// app, or the package Steam granted, shows up in the library. Steam's answer
/// alone is not proof: it has reported grants that never reached the account.
/// </summary>
internal sealed class VerifiedLicenseClaimer
{
    public const string AlreadyOwnedReason = "Already in the library";
    public const string NotInLibraryReason = "Steam said granted but it is not in the library";

    private const int MaxAppsPerRequest = 50;
    private const int VerifyPolls = 5;

    // Steam rate-limits license requests fired back to back.
    private static readonly TimeSpan RequestGap = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan VerifyPollDelay = TimeSpan.FromSeconds(3);

    private readonly AccountLibrary _library;
    private readonly Func<uint, uint?, Task<(IReadOnlyList<uint> Packages, string? Failure)>> _claimOne;
    private readonly Func<TimeSpan, Task> _delay;

    /// <param name="library">The account's library.</param>
    /// <param name="claimOne">Requests one app (with its free package, if any); the failure is null when Steam granted it.</param>
    /// <param name="delay">Waits between requests and between library checks.</param>
    public VerifiedLicenseClaimer(
        AccountLibrary library,
        Func<uint, uint?, Task<(IReadOnlyList<uint> Packages, string? Failure)>> claimOne,
        Func<TimeSpan, Task> delay)
    {
        _library = library;
        _claimOne = claimOne;
        _delay = delay;
    }

    public async Task<LicenseClaimReport> ClaimAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages)
    {
        uint[] requested = appIds.Where(appId => appId > 0).Distinct().Take(MaxAppsPerRequest).ToArray();
        HashSet<uint> owned = [.. await _library.OwnedAmongAsync(requested, freePackages).ConfigureAwait(false)];
        Dictionary<uint, IReadOnlyList<uint>> grants = [];
        Dictionary<uint, string> failed = [];

        // One request per app: Steam answers a whole batch with a single result
        // code, so one ungrantable id used to bury every other grant.
        foreach (uint appId in requested.Where(appId => !owned.Contains(appId)))
        {
            if (grants.Count + failed.Count > 0)
            {
                await _delay(RequestGap).ConfigureAwait(false);
            }

            uint? package = freePackages is not null && freePackages.TryGetValue(appId, out uint free) ? free : null;
            (IReadOnlyList<uint> packages, string? failure) = await _claimOne(appId, package).ConfigureAwait(false);

            if (failure is null)
            {
                grants[appId] = packages;
            }
            else
            {
                failed[appId] = failure;
            }
        }

        HashSet<uint> verified = await VerifyAsync(grants).ConfigureAwait(false);

        foreach (uint appId in grants.Keys.Where(appId => !verified.Contains(appId)))
        {
            failed[appId] = NotInLibraryReason;
        }

        return new LicenseClaimReport(
            [.. requested.Where(verified.Contains)],
            [.. grants.Where(grant => verified.Contains(grant.Key)).SelectMany(grant => grant.Value).Distinct()],
            [.. requested.Where(owned.Contains)],
            failed);
    }

    /// <summary>Re-reads the library a few times until every granted app shows up in it.</summary>
    private async Task<HashSet<uint>> VerifyAsync(Dictionary<uint, IReadOnlyList<uint>> grants)
    {
        HashSet<uint> verified = [];

        // The package Steam named proves a DLC, which the owned-games list leaves out.
        var grantedPackages = grants
            .Where(grant => grant.Value.Count > 0)
            .ToDictionary(grant => grant.Key, grant => grant.Value[0]);

        for (int poll = 0; poll < VerifyPolls && verified.Count < grants.Count; poll++)
        {
            await _delay(VerifyPollDelay).ConfigureAwait(false);
            _library.Forget();

            IReadOnlyList<uint> landed = await _library
                .OwnedAmongAsync(grants.Keys.Where(appId => !verified.Contains(appId)), grantedPackages)
                .ConfigureAwait(false);
            verified.UnionWith(landed);
        }

        return verified;
    }
}

/// <summary>
/// The failing apps already reported for one account, so a retry every sweep
/// does not repeat them. Kept by the manager per account: it outlives the
/// account's workers, so a restart does not report them again either.
/// </summary>
internal sealed class ReportedClaimFailures
{
    private readonly Lock _gate = new();
    private readonly HashSet<uint> _reported = [];

    /// <summary>
    /// The failures of <paramref name="report"/> not reported before. An app
    /// that has since been added or found owned can be reported again later.
    /// </summary>
    public IReadOnlyDictionary<uint, string> Fresh(LicenseClaimReport report)
    {
        Dictionary<uint, string> fresh = [];

        lock (_gate)
        {
            _reported.ExceptWith(report.Added);
            _reported.ExceptWith(report.AlreadyOwned);

            foreach ((uint appId, string reason) in report.Failed)
            {
                if (_reported.Add(appId))
                {
                    fresh[appId] = reason;
                }
            }
        }

        return fresh;
    }
}
