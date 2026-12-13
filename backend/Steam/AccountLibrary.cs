namespace Presence.Steam;

/// <summary>
/// What one account owns: the apps of Steam's owned-games list, read once and
/// again after every license change, plus the packages of the last license
/// list. The owned-games list leaves DLC out, so an app also counts as owned
/// when the package that grants it is on the license list.
/// </summary>
internal sealed class AccountLibrary
{
    private readonly Func<Task<IReadOnlySet<uint>?>> _readOwnedApps;
    private readonly Lock _gate = new();
    private Task<IReadOnlySet<uint>?>? _ownedApps;
    private HashSet<uint> _ownedPackages = [];

    /// <param name="readOwnedApps">Reads the owned app ids from Steam; null when it could not.</param>
    public AccountLibrary(Func<Task<IReadOnlySet<uint>?>> readOwnedApps) => _readOwnedApps = readOwnedApps;

    /// <summary>Steam sends the whole license list at logon and again whenever a license is added.</summary>
    public void SetOwnedPackages(IEnumerable<uint> packageIds)
    {
        var packages = packageIds.ToHashSet();

        lock (_gate)
        {
            _ownedPackages = packages;
            _ownedApps = null;
        }
    }

    /// <summary>Drops the cached owned-games list, so the next check reads it from Steam again.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _ownedApps = null;
        }
    }

    /// <summary>
    /// Which of <paramref name="appIds"/> the account owns: listed in its owned
    /// games, or granted by a package of <paramref name="packages"/> (app id →
    /// package id) that is on its license list.
    /// </summary>
    public async Task<IReadOnlyList<uint>> OwnedAmongAsync(
        IEnumerable<uint> appIds,
        IReadOnlyDictionary<uint, uint>? packages) =>
        SelectOwned(appIds, packages, await OwnedAppsAsync().ConfigureAwait(false) ?? new HashSet<uint>());

    /// <summary>
    /// Like <see cref="OwnedAmongAsync"/>, but null when the owned-games list
    /// could not be read: ownership is then unknown, not "nothing".
    /// </summary>
    public async Task<IReadOnlyList<uint>?> KnownOwnedAmongAsync(
        IEnumerable<uint> appIds,
        IReadOnlyDictionary<uint, uint>? packages) =>
        await OwnedAppsAsync().ConfigureAwait(false) is { } ownedApps
            ? SelectOwned(appIds, packages, ownedApps)
            : null;

    private List<uint> SelectOwned(
        IEnumerable<uint> appIds,
        IReadOnlyDictionary<uint, uint>? packages,
        IReadOnlySet<uint> ownedApps)
    {
        HashSet<uint> ownedPackages;

        lock (_gate)
        {
            ownedPackages = _ownedPackages;
        }

        return appIds
            .Where(appId => ownedApps.Contains(appId)
                || (packages is not null
                    && packages.TryGetValue(appId, out uint package)
                    && ownedPackages.Contains(package)))
            .ToList();
    }

    /// <summary>Every app of the owned-games list (DLC left out); null when it could not be read.</summary>
    public async Task<IReadOnlySet<uint>?> OwnedAppsAsync()
    {
        Task<IReadOnlySet<uint>?> read;

        lock (_gate)
        {
            read = _ownedApps ??= _readOwnedApps();
        }

        IReadOnlySet<uint>? owned = await read.ConfigureAwait(false);

        if (owned is null)
        {
            // A failed read is not kept: the next check asks Steam again.
            lock (_gate)
            {
                if (_ownedApps == read)
                {
                    _ownedApps = null;
                }
            }
        }

        return owned;
    }
}
