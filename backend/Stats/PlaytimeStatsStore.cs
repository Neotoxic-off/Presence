using System.Text.Json;
using Serilog;

namespace Presence.Stats;

/// <summary>
/// Persists cumulative emulated in-game seconds per account in the data volume.
/// </summary>
public sealed class PlaytimeStatsStore
{
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _seconds;

    public PlaytimeStatsStore(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        _seconds = Load();
    }

    public long GetSeconds(string username)
    {
        lock (_gate)
        {
            return _seconds.GetValueOrDefault(username);
        }
    }

    public void AddSeconds(string username, long seconds)
    {
        if (seconds <= 0)
        {
            return;
        }

        lock (_gate)
        {
            _seconds[username] = _seconds.GetValueOrDefault(username) + seconds;
            Save();
        }
    }

    public void Delete(string username)
    {
        lock (_gate)
        {
            if (_seconds.Remove(username))
            {
                Save();
            }
        }
    }

    private Dictionary<string, long> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(_path))
                    ?? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not read stats file {Path}", _path);
        }

        return new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_seconds));
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not write stats file {Path}", _path);
        }
    }
}
