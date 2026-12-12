using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Steam's "granted" is not proof: a claim of 1172470 came back granted yet the
/// game stayed claimable. Only the account's library decides what was added.
/// </summary>
public sealed class VerifiedLicenseClaimerTests
{
    private const uint Apex = 1172470;
    private const uint Dlc = 1300710;
    private const uint DlcPackage = 1963242;

    private static readonly TimeSpan RequestGap = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan VerifyPoll = TimeSpan.FromSeconds(3);

    private readonly HashSet<uint> _ownedApps = [];
    private readonly List<uint> _asked = [];
    private readonly List<TimeSpan> _waits = [];
    private readonly AccountLibrary _library;

    /// <summary>What Steam answers per app; a missing app is granted with no package.</summary>
    private readonly Dictionary<uint, (IReadOnlyList<uint> Packages, string? Failure)> _answers = [];

    /// <summary>Runs on every wait, so a test can land a grant in the library mid-claim.</summary>
    private Action<int>? _onWait;

    public VerifiedLicenseClaimerTests() =>
        _library = new AccountLibrary(() => Task.FromResult<IReadOnlySet<uint>?>(_ownedApps.ToHashSet()));

    private VerifiedLicenseClaimer NewClaimer() =>
        new(
            _library,
            (appId, _) =>
            {
                _asked.Add(appId);
                return Task.FromResult(_answers.GetValueOrDefault(appId, ([], null)));
            },
            wait =>
            {
                _waits.Add(wait);
                _onWait?.Invoke(_waits.Count);
                return Task.CompletedTask;
            });

    [Fact]
    public async Task Claim_WhenSteamSaysGrantedButTheLibraryNeverShowsIt_ReportsItNotAdded()
    {
        _answers[Apex] = ([1000u], null);

        LicenseClaimReport report = await NewClaimer().ClaimAsync([Apex], null);

        Assert.Empty(report.Added);
        Assert.Equal(VerifiedLicenseClaimer.NotInLibraryReason, report.Failed[Apex]);
        Assert.Equal(Enumerable.Repeat(VerifyPoll, 5), _waits);
    }

    [Fact]
    public async Task Claim_CountsAGrantOnceTheLibraryShowsIt()
    {
        _onWait = waits => { if (waits == 2) _ownedApps.Add(Apex); };

        LicenseClaimReport report = await NewClaimer().ClaimAsync([Apex], null);

        Assert.Equal([Apex], report.Added);
        Assert.Empty(report.Failed);
        Assert.Equal(2, _waits.Count);
    }

    [Fact]
    public async Task Claim_SkipsAppsAlreadyInTheLibraryWithoutAskingSteam()
    {
        _ownedApps.Add(Apex);

        LicenseClaimReport report = await NewClaimer().ClaimAsync([Apex], null);

        Assert.Equal([Apex], report.AlreadyOwned);
        Assert.Empty(report.Added);
        Assert.Empty(report.Failed);
        Assert.Empty(_asked);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task Claim_SkipsADlcWhoseFreePackageIsOnTheLicenseList()
    {
        _library.SetOwnedPackages([DlcPackage]);

        LicenseClaimReport report = await NewClaimer().ClaimAsync([Dlc], new Dictionary<uint, uint> { [Dlc] = DlcPackage });

        Assert.Equal([Dlc], report.AlreadyOwned);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Claim_CountsADlcOnceTheGrantedPackageReachesTheLicenseList()
    {
        // The owned-games list never shows a DLC: only its package proves it.
        _answers[Dlc] = ([DlcPackage], null);
        _onWait = _ => _library.SetOwnedPackages([DlcPackage]);

        LicenseClaimReport report = await NewClaimer().ClaimAsync([Dlc], null);

        Assert.Equal([Dlc], report.Added);
        Assert.Equal([DlcPackage], report.Packages);
    }

    [Fact]
    public async Task Claim_KeepsSteamsReasonForARefusalWithoutWaitingOnTheLibrary()
    {
        _answers[10] = ([], "not free on demand");
        _answers[20] = ([], "rate limited");

        LicenseClaimReport report = await NewClaimer().ClaimAsync([10, 20, 0, 10], null);

        Assert.Equal(new Dictionary<uint, string> { [10] = "not free on demand", [20] = "rate limited" }, report.Failed);
        Assert.Equal([10u, 20u], _asked);
        Assert.Equal([RequestGap], _waits);
    }

    [Fact]
    public async Task ReportedClaimFailures_ReportAFailingAppOnceUntilItLands()
    {
        _answers[10] = ([], "refused");
        ReportedClaimFailures reported = new();

        IReadOnlyDictionary<uint, string> first = reported.Fresh(await NewClaimer().ClaimAsync([10], null));
        // A restarted worker has a new claimer but the account keeps its reported failures.
        IReadOnlyDictionary<uint, string> repeated = reported.Fresh(await NewClaimer().ClaimAsync([10], null));
        _ownedApps.Add(10);
        _library.Forget();
        IReadOnlyDictionary<uint, string> owned = reported.Fresh(await NewClaimer().ClaimAsync([10], null));
        _ownedApps.Remove(10);
        _library.Forget();
        IReadOnlyDictionary<uint, string> again = reported.Fresh(await NewClaimer().ClaimAsync([10], null));

        Assert.Equal([10u], first.Keys);
        Assert.Empty(repeated);
        Assert.Empty(owned);
        Assert.Equal([10u], again.Keys);
    }
}
