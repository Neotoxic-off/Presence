using System.Globalization;
using Serilog;
using SteamKit2;

namespace Presence.Steam;

/// <summary>A changed package whose PICS info looks like a free one, and the apps it grants.</summary>
internal sealed record FreePackageHint(uint PackageId, IReadOnlyList<uint> AppIds);

/// <summary>
/// Which PICS package info looks free, read from the package KeyValues the way
/// SteamDB and ASF's free-packages plugins read it:
/// <c>billingtype</c> is <see cref="EBillingType.FreeOnDemand"/> (12) or
/// <see cref="EBillingType.NoCost"/> (0), <c>status</c> is
/// <see cref="EPackageStatus.Available"/> (0, or absent), <c>extended/freeweekend</c>
/// is not set (a free weekend is not kept), and <c>appids</c> lists at least
/// one app. The field names follow SteamKit2's EBillingType and EPackageStatus
/// and the public PICS dumps; they were not checked against a live answer, so
/// a hint is never claimed on its own: <see cref="PicsPromoWatcher"/> keeps it
/// only when <c>StoreBrowse.GetItems</c> confirms a giveaway.
/// </summary>
internal static class PicsFreePackages
{
    public static FreePackageHint? Hint(uint packageId, KeyValue package)
    {
        bool freeBilling = package["billingtype"].Value is { } billing
            && int.TryParse(billing, NumberStyles.None, CultureInfo.InvariantCulture, out int billingType)
            && (EBillingType)billingType is EBillingType.FreeOnDemand or EBillingType.NoCost;
        bool available = package["status"].AsInteger((int)EPackageStatus.Available) == (int)EPackageStatus.Available;
        bool freeWeekend = package["extended"]["freeweekend"].AsBoolean();
        uint[] appIds = [.. package["appids"].Children.Select(app => app.AsUnsignedInteger()).Where(appId => appId > 0).Distinct()];

        return freeBilling && available && !freeWeekend && appIds.Length > 0 ? new FreePackageHint(packageId, appIds) : null;
    }
}

/// <summary>
/// Catches free-to-keep promotions within minutes: every
/// <see cref="Interval"/> it asks one logged-on account's Steam connection for
/// the packages changed since the last change number (kept in memory and on
/// disk), reads their PICS info in bounded batches, and hands the giveaways the
/// store confirms to the free-games list, where they join the sweep's games
/// (deduplicated by app id) and the auto-claim. No account logged on: it waits.
/// </summary>
internal sealed class PicsPromoWatcher(FreeGamesWatcher feed, string statePath, TimeProvider clock, ILogger logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    public const int MaxPackagesPerPoll = 100;
    public const int PackagesPerCall = 50;
    public const int MaxAppsChecked = 50;

    private uint _changeNumber = ReadChangeNumber(statePath, logger);

    public uint ChangeNumber => _changeNumber;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(Interval, clock, cancellationToken).ConfigureAwait(false);
                await PollAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>One poll; the giveaways it added to the free-games list.</summary>
    public async Task<IReadOnlyList<FreeGame>> PollAsync(CancellationToken cancellationToken)
    {
        if (feed.StoreSource?.Invoke() is not { } store
            || await store.GetPicsChangesAsync(_changeNumber).ConfigureAwait(false) is not { } changes)
        {
            return [];
        }

        // A first poll or a gap too old for a diff lists nothing: start from here, the sweep covers the past.
        if (_changeNumber == 0 || changes.RequiresFullUpdate)
        {
            SaveChangeNumber(changes.CurrentChangeNumber);
            return [];
        }

        // Saved only once every batch answered: a silent one leaves the changes to read again at the next poll.
        if (await HintsAsync(store, changes.PackageIds).ConfigureAwait(false) is not { } hints)
        {
            return [];
        }

        SaveChangeNumber(changes.CurrentChangeNumber);
        IReadOnlyList<FreeGame> giveaways = await ConfirmAsync(store, hints).ConfigureAwait(false);

        if (giveaways.Count > 0)
        {
            logger.Information("PICS: {Count} new giveaway(s) confirmed by the store", giveaways.Count);
            await feed.AddFoundAsync(giveaways, cancellationToken).ConfigureAwait(false);
        }

        return giveaways;
    }

    /// <summary>The changed packages whose PICS info looks free; null when Steam left a batch unanswered.</summary>
    private static async Task<List<FreePackageHint>?> HintsAsync(IStoreSession store, IReadOnlyList<uint> packageIds)
    {
        // shortcut: past MaxPackagesPerPoll changed packages in one poll the rest is skipped; the 6-hourly sweep still catches them.
        List<FreePackageHint> hints = [];

        foreach (uint[] packages in packageIds.Distinct().Take(MaxPackagesPerPoll).Chunk(PackagesPerCall))
        {
            if (await store.GetPackageInfoAsync(packages).ConfigureAwait(false) is not { } info)
            {
                return null;
            }

            hints.AddRange(info.Select(package => PicsFreePackages.Hint(package.Key, package.Value)).OfType<FreePackageHint>());
        }

        return hints;
    }

    /// <summary>The hinted apps the store lists as giveaways now, each with its hinted package when the store names none.</summary>
    private async Task<IReadOnlyList<FreeGame>> ConfirmAsync(IStoreSession store, List<FreePackageHint> hints)
    {
        var packageOf = hints
            .SelectMany(hint => hint.AppIds.Select(appId => (AppId: appId, hint.PackageId)))
            .DistinctBy(entry => entry.AppId)
            .ToDictionary(entry => entry.AppId, entry => entry.PackageId);

        if (packageOf.Count == 0
            || await store.GetItemsAsync([.. packageOf.Keys.Take(MaxAppsChecked)]).ConfigureAwait(false) is not { } items)
        {
            return [];
        }

        return
        [
            .. StoreFreeFeed.Select(items, clock.GetUtcNow())
                .Where(game => !game.PermanentlyFree && packageOf.ContainsKey(game.AppId))
                .Select(game => game with { PackageId = game.PackageId ?? packageOf[game.AppId] }),
        ];
    }

    private void SaveChangeNumber(uint changeNumber)
    {
        _changeNumber = changeNumber;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(statePath)) ?? ".");
            AtomicFile.Write(statePath, System.Text.Encoding.UTF8.GetBytes(changeNumber.ToString(CultureInfo.InvariantCulture)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Warning(exception, "Could not write the PICS change number");
        }
    }

    private static uint ReadChangeNumber(string path, ILogger logger)
    {
        try
        {
            return File.Exists(path)
                && uint.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint changeNumber)
                    ? changeNumber
                    : 0;
        }
        catch (IOException exception)
        {
            logger.Warning(exception, "Could not read the PICS change number; starting over");
            return 0;
        }
    }
}
