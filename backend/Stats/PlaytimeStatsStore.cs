using System.Text.Json;
using Serilog;

namespace Presence.Stats;

/// <summary>
/// Persists per-account stats in the data volume:
/// emulated seconds bucketed by app and day, plus connection counters.
/// Shape: { "playtime": { user: { appId: { "yyyy-MM-dd": seconds } } },
///          "counters": { user: { name: count } } }.
/// </summary>
public sealed class PlaytimeStatsStore
{
    public const string CounterConnects = "connects";
    public const string CounterAuths = "auths";
    public const string CounterDisconnects = "disconnects";
    public const string CounterSessionConflicts = "sessionConflicts";

    private sealed class StoreShape
    {
        public Dictionary<string, Dictionary<string, Dictionary<string, long>>> Playtime { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<string, long>> Counters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly string _path;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly StoreShape _data;

    public PlaytimeStatsStore(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        _data = Load();
    }

    public long GetSeconds(string username, uint appId)
    {
        lock (_gate)
        {
            return _data.Playtime.TryGetValue(username, out var apps)
                && apps.TryGetValue(appId.ToString(), out var days)
                    ? days.Values.Sum()
                    : 0;
        }
    }

    public IReadOnlyDictionary<uint, long> GetBreakdown(string username)
    {
        lock (_gate)
        {
            Dictionary<uint, long> breakdown = new();

            if (_data.Playtime.TryGetValue(username, out var apps))
            {
                foreach ((string appId, var days) in apps)
                {
                    if (uint.TryParse(appId, out uint parsed))
                    {
                        breakdown[parsed] = days.Values.Sum();
                    }
                }
            }

            return breakdown;
        }
    }

    /// <summary>Seconds per day (all apps combined) for the last <paramref name="days"/> days, oldest first, zero-filled.</summary>
    public IReadOnlyList<KeyValuePair<string, long>> GetDaily(string username, int days)
    {
        lock (_gate)
        {
            Dictionary<string, long> byDate = new();

            if (_data.Playtime.TryGetValue(username, out var apps))
            {
                foreach (var appDays in apps.Values)
                {
                    foreach ((string date, long seconds) in appDays)
                    {
                        byDate[date] = byDate.GetValueOrDefault(date) + seconds;
                    }
                }
            }

            DateTime today = DateTime.UtcNow.Date;

            return Enumerable.Range(0, days)
                .Select(offset => today.AddDays(offset - (days - 1)).ToString("yyyy-MM-dd"))
                .Select(date => new KeyValuePair<string, long>(date, byDate.GetValueOrDefault(date)))
                .ToList();
        }
    }

    public void AddSeconds(string username, uint appId, long seconds)
    {
        if (seconds <= 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!_data.Playtime.TryGetValue(username, out var apps))
            {
                apps = new Dictionary<string, Dictionary<string, long>>();
                _data.Playtime[username] = apps;
            }

            string appKey = appId.ToString();

            if (!apps.TryGetValue(appKey, out var days))
            {
                days = new Dictionary<string, long>();
                apps[appKey] = days;
            }

            string date = DateTime.UtcNow.ToString("yyyy-MM-dd");
            days[date] = days.GetValueOrDefault(date) + seconds;
            Save();
        }
    }

    public void Increment(string username, string counter)
    {
        lock (_gate)
        {
            if (!_data.Counters.TryGetValue(username, out var counters))
            {
                counters = new Dictionary<string, long>();
                _data.Counters[username] = counters;
            }

            counters[counter] = counters.GetValueOrDefault(counter) + 1;
            Save();
        }
    }

    public IReadOnlyDictionary<string, long> GetCounters(string username)
    {
        lock (_gate)
        {
            return _data.Counters.TryGetValue(username, out var counters)
                ? new Dictionary<string, long>(counters)
                : new Dictionary<string, long>();
        }
    }

    public void Delete(string username)
    {
        lock (_gate)
        {
            bool removed = _data.Playtime.Remove(username);
            removed |= _data.Counters.Remove(username);

            if (removed)
            {
                Save();
            }
        }
    }

    private StoreShape Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<StoreShape>(File.ReadAllText(_path)) ?? new StoreShape();
            }
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not read stats file {Path}", _path);
        }

        return new StoreShape();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_data));
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not write stats file {Path}", _path);
        }
    }
}
