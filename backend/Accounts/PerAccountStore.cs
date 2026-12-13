using System.Text.Json;
using Serilog;

namespace Presence.Accounts;

/// <summary>
/// One small JSON value per account, kept in memory and written whole to the
/// data volume on each change, so a restart remembers it.
/// </summary>
internal sealed class PerAccountStore<T>
    where T : class
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, T> _values = new(StringComparer.OrdinalIgnoreCase);

    public PerAccountStore(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        Reload();
    }

    /// <summary>The account's value, null when none was ever stored for it.</summary>
    public T? Get(string username)
    {
        lock (_gate)
        {
            return _values.GetValueOrDefault(username);
        }
    }

    /// <summary>Replaces the account's value with what <paramref name="update"/> makes of the stored one.</summary>
    public Task UpdateAsync(string username, Func<T?, T> update) =>
        SaveAsync(values => values[username] = update(values.GetValueOrDefault(username)));

    public Task RemoveAsync(string username) => SaveAsync(values => values.Remove(username));

    /// <summary>Reads the file, at start and again after a restore replaced it.</summary>
    public void Reload()
    {
        Dictionary<string, T> loaded = Load();

        lock (_gate)
        {
            _values.Clear();

            foreach ((string username, T value) in loaded)
            {
                // A hand-edited file can hold "alice" and "Alice": keep the last one rather than fail to start.
                if (!_values.TryAdd(username, value))
                {
                    _logger.Warning("{Path} holds {Username} twice, differing only in case; keeping the last one", _path, username);
                    _values[username] = value;
                }
            }
        }
    }

    private async Task SaveAsync(Action<Dictionary<string, T>> change)
    {
        byte[] json;

        lock (_gate)
        {
            change(_values);
            json = JsonSerializer.SerializeToUtf8Bytes(_values, JsonOptions);
        }

        // shortcut: two saves finishing together may land in either order on disk, which costs at
        // most one stale entry after a restart; serialize the writes if that ever shows up.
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

    private Dictionary<string, T> Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, T>>(File.ReadAllText(_path), JsonOptions) ?? []
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read {Path}", _path);
            return [];
        }
    }
}
