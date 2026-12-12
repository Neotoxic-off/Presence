using System.Net;
using Serilog;

namespace Presence.Steam;

/// <summary>
/// Store-side claim of a free package — the only way Steam hands out a
/// free-to-keep promotion. Counted only once the package shows up in the
/// license list; the store's own answer is too erratic to trust.
/// </summary>
internal sealed class StoreLicenseClaimer
{
    private const int ConfirmPolls = 20;
    private static readonly TimeSpan ConfirmPollDelay = TimeSpan.FromMilliseconds(500);

    private readonly Func<uint, Task<SteamWebResponse?>> _postClaim;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly ILogger _logger;

    /// <summary>Package ids the account holds, from Steam's last license list.</summary>
    private volatile HashSet<uint> _ownedPackages = [];

    /// <param name="postClaim">Posts the store's free-license form for a package; null when no web session opens.</param>
    public StoreLicenseClaimer(Func<uint, Task<SteamWebResponse?>> postClaim, Func<TimeSpan, Task> delay, ILogger logger)
    {
        _postClaim = postClaim;
        _delay = delay;
        _logger = logger;
    }

    /// <summary>Steam sends the whole list at logon and again whenever a license is added.</summary>
    public void SetOwnedPackages(IEnumerable<uint> packageIds) => _ownedPackages = packageIds.ToHashSet();

    /// <summary>Null when the package showed up in the license list, else why it did not.</summary>
    public async Task<string?> ClaimAsync(uint packageId)
    {
        if (_ownedPackages.Contains(packageId))
        {
            return "already on the account";
        }

        SteamWebResponse? response;

        try
        {
            response = await _postClaim(packageId).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            _logger.Warning("Store claim of package {PackageId} failed: {Error}", packageId, exception.Message);
            return "the store could not be reached, retry later";
        }

        if (response is null)
        {
            return "could not open a store session for this account";
        }

        if (response.Status != HttpStatusCode.OK)
        {
            // The body is the store's answer only: our cookies never echo back in it.
            _logger.Warning(
                "Store claim of package {PackageId} answered HTTP {Status}: {Body}",
                packageId,
                (int)response.Status,
                StoreFreeLicense.Excerpt(response.Body));
        }

        for (int poll = 0; response.Status == HttpStatusCode.OK && poll < ConfirmPolls; poll++)
        {
            if (_ownedPackages.Contains(packageId))
            {
                _logger.Information("Package {PackageId} claimed on the store", packageId);
                return null;
            }

            await _delay(ConfirmPollDelay).ConfigureAwait(false);
        }

        return _ownedPackages.Contains(packageId) ? null : StoreFreeLicense.DescribeUnconfirmed(response);
    }
}
