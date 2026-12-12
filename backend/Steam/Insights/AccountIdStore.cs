using System.Text.Json;
using Serilog;

namespace Presence.Steam.Insights;

/// <summary>
/// A small set of ids per account, persisted so a restart remembers them: the
/// refresh tokens already seen, the Points Shop items already owned.
/// </summary>
internal sealed class AccountIdStore
{
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ulong[]> _known;

    public AccountIdStore(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        _known = new Dictionary<string, ulong[]>(Load(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The account's ids, null when none was ever stored for it.</summary>
    public IReadOnlySet<ulong>? Get(string username)
    {
        lock (_gate)
        {
            return _known.TryGetValue(username, out ulong[]? ids) ? ids.ToHashSet() : null;
        }
    }

    /// <summary>Replaces the account's ids: a revoked token never comes back, so the set stays small.</summary>
    public Task SetAsync(string username, IEnumerable<ulong> ids) => SaveAsync(username, _ => ids);

    /// <summary>Adds to the account's ids, keeping the ones already stored.</summary>
    public Task AddAsync(string username, IEnumerable<ulong> ids) => SaveAsync(username, known => known.Union(ids));

    private async Task SaveAsync(string username, Func<IEnumerable<ulong>, IEnumerable<ulong>> update)
    {
        byte[] json;

        lock (_gate)
        {
            _known[username] = update(_known.GetValueOrDefault(username) ?? []).ToArray();
            json = JsonSerializer.SerializeToUtf8Bytes(_known);
        }

        // shortcut: two saves finishing together may land in either order on disk, which costs
        // at most one repeated alert or redeem after a restart; serialize the writes if that ever shows up.
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
            await AtomicFile.WriteAsync(_path, new MemoryStream(json)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write {Path}", _path);
        }
    }

    private Dictionary<string, ulong[]> Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, ulong[]>>(File.ReadAllText(_path)) ?? []
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read {Path}", _path);
            return [];
        }
    }
}
