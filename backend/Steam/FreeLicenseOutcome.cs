using SteamKit2;

namespace Presence.Steam;

/// <summary>How a free-license request reads to the owner.</summary>
internal static class FreeLicenseOutcome
{
    /// <summary>
    /// Plain-language reason for an app Steam refused to grant. Owned apps are
    /// never requested, so an <c>OK</c> with no grant means a giveaway Steam
    /// only hands out from the store page.
    /// </summary>
    public static string Describe(EResult result) => result switch
    {
        EResult.OK => "Steam granted nothing — claim it from the store page",
        EResult.AccessDenied or EResult.InvalidState or EResult.Invalid or EResult.Fail =>
            "not free on demand — claim it from the store page",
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
