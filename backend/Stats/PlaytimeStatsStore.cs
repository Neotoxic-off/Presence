using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;

namespace Presence.Stats;

/// <summary>
/// Persists per-account stats in the data volume:
/// emulated seconds bucketed by app and day, plus connection counters.
/// Shape: { "playtime": { user: { appId: { "yyyy-MM-dd": seconds } } },
///          "counters": { user: { name: count } } }.
/// </summary>
internal sealed class PlaytimeStatsStore : IDisposable
{
    public const string CounterConnects = "connects";
    public const string CounterAuths = "auths";
    public const string CounterDisconnects = "disconnects";
    public const string CounterSessionConflicts = "sessionConflicts";

    // Populate keeps the case-insensitive dictionaries the properties start with.
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    private sealed class StoreShape
    {
        public Dictionary<string, Dictionary<string, Dictionary<string, long>>> Playtime { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<string, long>> Counters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Daily buckets older than this are folded into one bucket per month.</summary>
    private static readonly TimeSpan DailyDetail = TimeSpan.FromDays(90);

    /// <summary>Writes are coalesced over this window — a worker ticks every 5 min per app.</summary>
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(30);

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private StoreShape _data;
    private readonly Timer _saveTimer;
    private bool _dirty;
    private DateTime _lastCompaction = DateTime.MinValue;

    public PlaytimeStatsStore(string path, ILogger logger)
        : this(path, TimeProvider.System, logger)
    {
    }

    public PlaytimeStatsStore(string path, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _clock = clock;
        _logger = logger;
        _data = Load();
        _saveTimer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);

        lock (_gate)
        {
            if (Compact())
            {
                WriteToDisk();
            }
        }
    }

    /// <summary>
    /// Writes pending changes right away — called on shutdown so a stop never
    /// costs the last few minutes of stats.
    /// </summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (!_dirty)
            {
                return;
            }

            Compact();
            WriteToDisk();
            _dirty = false;
        }
    }

    /// <summary>Re-reads the file after a restore replaced it; pending changes are dropped.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            _data = Load();
            _dirty = false;
        }
    }

    public void Dispose() => _saveTimer.Dispose();

    public long GetSeconds(string username, uint appId)
    {
        lock (_gate)
        {
            return _data.Playtime.TryGetValue(username, out Dictionary<string, Dictionary<string, long>>? apps)
                && apps.TryGetValue(appId.ToString(), out Dictionary<string, long>? days)
                    ? days.Values.Sum()
                    : 0;
        }
    }

    public IReadOnlyDictionary<uint, long> GetBreakdown(string username)
    {
        lock (_gate)
        {
            Dictionary<uint, long> breakdown = new();

            if (_data.Playtime.TryGetValue(username, out Dictionary<string, Dictionary<string, long>>? apps))
            {
                foreach ((string appId, Dictionary<string, long>? days) in apps)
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

            if (_data.Playtime.TryGetValue(username, out Dictionary<string, Dictionary<string, long>>? apps))
            {
                foreach (Dictionary<string, long> appDays in apps.Values)
                {
                    foreach ((string date, long seconds) in appDays)
                    {
                        byDate[date] = byDate.GetValueOrDefault(date) + seconds;
                    }
                }
            }

            DateTime today = _clock.GetUtcNow().UtcDateTime.Date;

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
            if (!_data.Playtime.TryGetValue(username, out Dictionary<string, Dictionary<string, long>>? apps))
            {
                apps = new Dictionary<string, Dictionary<string, long>>();
                _data.Playtime[username] = apps;
            }

            string appKey = appId.ToString();

            if (!apps.TryGetValue(appKey, out Dictionary<string, long>? days))
            {
                days = new Dictionary<string, long>();
                apps[appKey] = days;
            }

            string date = _clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd");
            days[date] = days.GetValueOrDefault(date) + seconds;
            Save();
        }
    }

    public void Increment(string username, string counter)
    {
        lock (_gate)
        {
            if (!_data.Counters.TryGetValue(username, out Dictionary<string, long>? counters))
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
            return _data.Counters.TryGetValue(username, out Dictionary<string, long>? counters)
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read stats file {Path}", _path);
        }

        return new StoreShape();
    }

    /// <summary>
    /// Marks the store dirty and arms the write timer. Every running account
    /// commits playtime for each of its announced games every 5 minutes, so
    /// writing on the spot would rewrite the whole file dozens of times a
    /// minute; one write per <see cref="SaveDelay"/> is enough.
    /// </summary>
    private void Save()
    {
        if (_dirty)
        {
            return; // a write is already pending
        }

        _dirty = true;
        _saveTimer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Folds day buckets older than <see cref="DailyDetail"/> into a single
    /// bucket per month (keyed on the 1st), so a long-running install doesn't
    /// grow one entry per day per game forever. Runs at most once a day.
    /// True when something moved. Caller holds the lock.
    /// </summary>
    private bool Compact()
    {
        DateTime today = _clock.GetUtcNow().UtcDateTime.Date;

        if (_lastCompaction == today)
        {
            return false;
        }

        _lastCompaction = today;
        string cutoff = today.Subtract(DailyDetail).ToString("yyyy-MM-dd");
        bool changed = false;

        foreach (Dictionary<string, Dictionary<string, long>> apps in _data.Playtime.Values)
        {
            foreach ((string appId, Dictionary<string, long>? days) in apps)
            {
                var old = days.Keys
                    .Where(date => string.CompareOrdinal(date, cutoff) < 0 && !date.EndsWith("-01"))
                    .ToList();

                foreach (string date in old)
                {
                    string month = date[..7] + "-01";
                    days[month] = days.GetValueOrDefault(month) + days[date];
                    days.Remove(date);
                    changed = true;
                }

                apps[appId] = days;
            }
        }

        if (changed)
        {
            _logger.Information("Compacted stats older than {Cutoff} into monthly buckets", cutoff);
        }

        return changed;
    }

    private void WriteToDisk()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(_data));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write stats file {Path}", _path);
        }
    }
}
