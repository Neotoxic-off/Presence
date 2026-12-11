using SteamKit2;

namespace Presence.Steam;

/// <summary>How a free-license request reads to the owner.</summary>
internal static class FreeLicenseOutcome
{
    /// <summary>
    /// Plain-language reason for an app Steam refused to grant. An <c>OK</c> with
    /// no grant is deliberately ambiguous: Steam answers exactly that both for a
    /// game the account already holds and for a giveaway it only hands out from
    /// the store page, and the session cannot tell them apart.
    /// </summary>
    public static string Describe(EResult result) => result switch
    {
        EResult.OK => "already on the account, or claimable only from the store page",
        EResult.AccessDenied or EResult.InvalidState or EResult.Invalid or EResult.Fail =>
            "not free on demand — claim it from the store page",
        EResult.RateLimitExceeded => "rate limited by Steam, retry in a minute",
        EResult.Timeout => "Steam did not answer in time",
        _ => result.ToString(),
    };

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
