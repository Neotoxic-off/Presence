using System.Text.Json;
using Serilog;

namespace Presence.Notifications;

/// <summary>One in-app notification. <paramref name="Level"/> is one of the <see cref="NotificationFeed"/> levels.</summary>
internal sealed record AppNotification(
    long Id, DateTimeOffset At, string? Username, string Title, string Detail, string Level)
{
    /// <summary>The account page tab it opens; derived from the title, so older items get one too.</summary>
    public string Section => NotificationSections.Of(Title);
}

/// <summary>A notification before the feed numbers and dates it.</summary>
internal sealed record NotificationDraft(string? Username, string Title, string Detail, string Level);

/// <summary>The feed, newest first, and how many items came after the last "mark all read".</summary>
internal sealed record NotificationPage(IReadOnlyList<AppNotification> Items, int Unread);

/// <summary>
/// The in-app copy of every Discord notification, in notifications.json in the
/// data volume: the newest <see cref="Capacity"/> items plus a read marker.
/// </summary>
internal sealed class NotificationFeed
{
    public const int Capacity = 200;

    public const string Success = "success";
    public const string Info = "info";
    public const string Warning = "warning";
    public const string Error = "error";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private List<AppNotification> _items = [];

    /// <summary>Items with a higher id are unread, for a reader without a marker of their own.</summary>
    private long _lastReadId;

    /// <summary>Each signed-in user's own marker, by user id.</summary>
    private Dictionary<string, long> _lastReadByUser = [];

    public NotificationFeed(string path, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _clock = clock;
        _logger = logger;
        Load();
    }

    public void Add(IReadOnlyList<NotificationDraft> drafts)
    {
        if (drafts.Count == 0)
        {
            return;
        }

        DateTimeOffset now = _clock.GetUtcNow();

        lock (_gate)
        {
            // Ids follow the clock (milliseconds x 1000), not a dense count, so a visitor's gaps say nothing about hidden items.
            // shortcut: adds in the same millisecond, and drafts of one batch, still get consecutive ids; use a per-reader cursor if that matters.
            long firstId = Math.Max(Math.Max(NewestId, _lastReadId), now.ToUnixTimeMilliseconds() * 1000) + drafts.Count;

            // The first draft gets the highest id, so a batch reads in its own order, newest first.
            IEnumerable<AppNotification> added = drafts.Select((draft, index) => new AppNotification(
                firstId - index, now, draft.Username, draft.Title, draft.Detail, draft.Level));

            _items = [.. added.Concat(_items).Take(Capacity)];
            Save();
        }
    }

    public NotificationPage Page() => Page(null, _ => true);

    /// <summary>The items <paramref name="visible"/> keeps, unread against <paramref name="reader"/>'s own marker.</summary>
    public NotificationPage Page(string? reader, Func<AppNotification, bool> visible)
    {
        lock (_gate)
        {
            long lastRead = LastReadOf(reader);
            List<AppNotification> items = [.. _items.Where(visible)];
            return new NotificationPage(items, items.Count(item => item.Id > lastRead));
        }
    }

    public void MarkReadUpTo(long upTo) => MarkReadUpTo(upTo, null);

    /// <summary>Marks read every item up to <paramref name="upTo"/>, never one added after it.</summary>
    public void MarkReadUpTo(long upTo, string? reader)
    {
        lock (_gate)
        {
            long previous = LastReadOf(reader);
            long lastRead = Math.Max(previous, Math.Min(upTo, NewestId));

            if (lastRead == previous)
            {
                return;
            }

            if (reader is null)
            {
                _lastReadId = lastRead;
            }
            else
            {
                _lastReadByUser[reader] = lastRead;
            }

            Save();
        }
    }

    /// <summary>A user who never marked anything starts from the shared marker of the single-admin days.</summary>
    private long LastReadOf(string? reader) =>
        reader is not null && _lastReadByUser.TryGetValue(reader, out long own) ? own : _lastReadId;

    /// <summary>Re-reads the file after a restore replaced it.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            Load();
        }
    }

    private long NewestId => _items.Count == 0 ? 0 : _items.Max(item => item.Id);

    private void Load()
    {
        try
        {
            FeedFile? stored = JsonSerializer.Deserialize<FeedFile>(File.ReadAllText(_path), JsonOptions);

            // JSON can hold nulls the types rule out.
            _items = (stored?.Items ?? [])
                .OfType<AppNotification>()
                .Where(item => item is { Title: not null, Detail: not null, Level: not null })
                .OrderByDescending(item => item.Id)
                .Take(Capacity)
                .ToList();
            _lastReadId = stored?.LastReadId ?? 0;
            _lastReadByUser = stored?.LastReadByUser ?? [];
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            _items = [];
            _lastReadId = 0;
            _lastReadByUser = [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read the notifications {Path}; starting empty", _path);
            _items = [];
            _lastReadId = 0;
            _lastReadByUser = [];
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(new FeedFile(_lastReadId, _items, _lastReadByUser), JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write the notifications {Path}", _path);
        }
    }

    private sealed record FeedFile(
        long LastReadId, IReadOnlyList<AppNotification?>? Items, Dictionary<string, long>? LastReadByUser = null);
}
