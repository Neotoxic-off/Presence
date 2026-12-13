using SteamKit2;

namespace Presence.Steam;

/// <summary>How a free-license request reads to the owner.</summary>
internal static class FreeLicenseOutcome
{
    private const string NotAvailableIn = "not available in ";
    private const string NotFreeOnDemand = "not free on demand — claim it from the store page";

    /// <summary>
    /// Whether <paramref name="reason"/> is Steam saying no for good (not free
    /// on demand, region-locked, refused by the store), not a failure worth a retry.
    /// </summary>
    public static bool IsRefusal(string reason) =>
        reason is NotFreeOnDemand or StoreFreeLicense.RefusedReason
        || reason.StartsWith(NotAvailableIn, StringComparison.Ordinal);

    /// <summary>
    /// Plain-language reason for an app Steam refused to grant. Owned apps are
    /// never requested, so an <c>OK</c> with no grant means a giveaway Steam
    /// only hands out from the store page.
    /// </summary>
    /// <param name="country">The account's store country: a region lock names it when known.</param>
    public static string Describe(EResult result, string? country = null) => result switch
    {
        EResult.RegionLocked => NotAvailableIn + (country ?? "this account's store region"),
        EResult.OK => "Steam granted nothing — claim it from the store page",
        EResult.AccessDenied or EResult.InvalidState or EResult.Invalid or EResult.Fail => NotFreeOnDemand,
        EResult.RateLimitExceeded => "rate limited by Steam, retry in a minute",
        EResult.Timeout => "Steam did not answer in time",
        _ => result.ToString(),
    };

    /// <summary>
    /// The answer to a claim: only apps seen in the library count as granted;
    /// owned apps are listed apart, and every other app comes with its reason.
    /// Ok unless something failed and nothing was added.
    /// </summary>
    public static FreeLicenseResult Result(LicenseClaimReport report, Func<uint, string> nameOf)
    {
        List<string> skipped =
        [
            .. report.AlreadyOwned.Select(appId => $"{nameOf(appId)} — {VerifiedLicenseClaimer.AlreadyOwnedReason}"),
            .. report.Failed.Select(failure => $"{nameOf(failure.Key)} — {failure.Value}"),
        ];

        return new FreeLicenseResult(
            report.Added.Count > 0 || report.Failed.Count == 0,
            report.Added,
            Summary(report.Added.Count, skipped),
            Ungranted: [.. report.Failed.Keys],
            Reasons: report.Failed,
            AlreadyOwned: report.AlreadyOwned);
    }

    /// <summary>One line for the whole request: what was added, what was skipped and why.</summary>
    public static string Summary(int grantedCount, IReadOnlyList<string> failures)
    {
        if (grantedCount == 0)
        {
            return $"Nothing added — {string.Join("; ", failures)}";
        }

        return failures.Count == 0
            ? $"Added {grantedCount} game(s)"
            : $"Added {grantedCount} game(s); skipped {string.Join("; ", failures)}";
    }
}
