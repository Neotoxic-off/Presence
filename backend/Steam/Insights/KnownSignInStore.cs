using System.Text.Json;
using Serilog;

namespace Presence.Steam.Insights;

/// <summary>
/// Refresh-token ids already seen per account, persisted so a restart does not
/// report every device as a new sign-in.
/// </summary>
internal sealed class KnownSignInStore
{
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ulong[]> _known;

    public KnownSignInStore(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        _known = new Dictionary<string, ulong[]>(Load(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Ids seen at the previous check, null when the account was never checked.</summary>
    public IReadOnlySet<ulong>? Get(string username)
    {
        lock (_gate)
        {
            return _known.TryGetValue(username, out ulong[]? ids) ? ids.ToHashSet() : null;
        }
    }

    /// <summary>Replaces the account's ids: a revoked token never comes back, so the set stays small.</summary>
    public async Task SetAsync(string username, IEnumerable<ulong> ids)
    {
        byte[] json;

        lock (_gate)
        {
            _known[username] = ids.ToArray();
            json = JsonSerializer.SerializeToUtf8Bytes(_known);
        }

        // shortcut: two checks finishing together may land in either order on disk, which costs
        // at most one repeated alert after a restart; serialize the writes if that ever shows up.
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
            await AtomicFile.WriteAsync(_path, new MemoryStream(json)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write known sign-ins {Path}", _path);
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
            _logger.Warning(exception, "Could not read known sign-ins {Path}", _path);
            return [];
        }
    }
}
