using System.Text.Json;
using Serilog;

namespace Presence.Notifications;

public sealed record ActivityEvent(string Timestamp, string Username, string Level, string Message);

/// <summary>
/// Ring buffer of recent activity events, persisted to the data volume so the
/// dashboard log survives restarts.
/// </summary>
public sealed class EventLog
{
    private const int Capacity = 200;

    private readonly string _path;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly LinkedList<ActivityEvent> _events;

    public EventLog(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        _events = Load();
    }

    public void Add(string username, string level, string message)
    {
        ActivityEvent entry = new(
            DateTimeOffset.UtcNow.ToString("O"),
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
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not read event log {Path}", _path);
        }

        return new LinkedList<ActivityEvent>();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_events));
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not write event log {Path}", _path);
        }
    }
}
