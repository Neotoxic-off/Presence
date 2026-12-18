using System.Text.Json;
using Serilog;

namespace Presence.Notifications;

internal sealed record ActivityEvent(string Timestamp, string Username, string Level, string Message);

/// <summary>
/// Ring buffer of recent activity events, persisted to the data volume so the
/// dashboard log survives restarts.
/// </summary>
internal sealed class EventLog
{
    private const int Capacity = 200;

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private LinkedList<ActivityEvent> _events;

    public EventLog(string path, ILogger logger)
        : this(path, TimeProvider.System, logger)
    {
    }

    public EventLog(string path, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _clock = clock;
        _logger = logger;
        _events = Load();
    }

    public void Add(string username, string level, string message)
    {
        ActivityEvent entry = new(
            _clock.GetUtcNow().ToString("O"),
            username,
            level,
            message);

        lock (_gate)
        {
            _events.AddFirst(entry);

            while (_events.Count > Capacity)
            {
                _events.RemoveLast();
            }

            Save();
        }
    }

    /// <summary>Re-reads the file after a restore replaced it.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            _events = Load();
        }
    }

    public IReadOnlyList<ActivityEvent> GetRecent(int limit)
    {
        lock (_gate)
        {
            return _events.Take(Math.Clamp(limit, 1, Capacity)).ToList();
        }
    }

    private LinkedList<ActivityEvent> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                List<ActivityEvent>? stored =
                    JsonSerializer.Deserialize<List<ActivityEvent>>(File.ReadAllText(_path));

                if (stored is not null)
                {
                    return new LinkedList<ActivityEvent>(stored);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read event log {Path}", _path);
        }

        return new LinkedList<ActivityEvent>();
    }

    private void Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(_events));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write event log {Path}", _path);
        }
    }
}
