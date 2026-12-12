namespace Presence.Steam;

/// <summary>
/// The free games auto-claim already offered each account, counted once its
/// claim reached Steam. A stopped account costs a Steam logon, so auto-claim
/// reaches it only when the list holds a game it was not offered yet. Kept in
/// memory: after a restart every stopped account is offered the current list once.
/// </summary>
internal sealed class AutoClaimOffers
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, HashSet<uint>> _offered = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="appIds"/> holds one not offered to the account yet.</summary>
    public bool HasNew(string username, IEnumerable<uint> appIds)
    {
        lock (_gate)
        {
            HashSet<uint> offered = _offered.GetValueOrDefault(username) ?? [];
            return !offered.IsSupersetOf(appIds);
        }
    }

    public void MarkOffered(string username, IEnumerable<uint> appIds)
    {
        lock (_gate)
        {
            if (!_offered.TryGetValue(username, out HashSet<uint>? offered))
            {
                offered = [];
                _offered[username] = offered;
            }

            offered.UnionWith(appIds);
        }
    }
}
