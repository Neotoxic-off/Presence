using Presence.Steam.Insights;

namespace Presence.Security;

/// <summary>
/// One write or sign-in: who (as they were at that moment), through what
/// credential, on which route and account, and the status it got. Never a
/// body, so never a password, token, code, URL or message: only the name of
/// what the write acted on, set by its endpoint (null in older entries).
/// </summary>
internal sealed record AuditEntry(
    DateTimeOffset Time,
    string UserId,
    string Username,
    string Role,
    string Via,
    string Method,
    string Route,
    string? Account,
    string? Target,
    int Status,
    string Client,
    string? TargetName = null);

internal sealed record AuditPage(IReadOnlyList<AuditEntry> Entries, int Total, int Page, int PageSize);

/// <summary>The audit trail: append-only through the API, kept <see cref="Retention"/>.</summary>
internal sealed class AuditLog
{
    public const int PageSize = 50;

    // shortcut: a cap on top of the retention, so a script looping on writes cannot grow the file without end; raise it if real use reaches it.
    public const int MaxEntries = 10_000;

    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    private readonly JsonStateFile<List<AuditEntry>> _file;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly List<AuditEntry> _entries;

    public AuditLog(JsonStateFile<List<AuditEntry>> file, TimeProvider time)
    {
        _file = file;
        _time = time;
        _entries = [.. file.Load().OfType<AuditEntry>()];
    }

    /// <summary>Appends <paramref name="entry"/>, dropping what is past the retention on the way.</summary>
    public void Add(AuditEntry entry)
    {
        DateTimeOffset now = _time.GetUtcNow();

        lock (_gate)
        {
            _entries.RemoveAll(old => now - old.Time >= Retention);
            _entries.Add(entry);

            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(0, _entries.Count - MaxEntries);
            }

            _file.Save(_entries);
        }
    }

    /// <summary>Newest first, filtered by actor user id and by account (either may be null), one page of <see cref="PageSize"/>.</summary>
    public AuditPage Query(string? userId, string? account, int page)
    {
        lock (_gate)
        {
            List<AuditEntry> matching = [.. Enumerable.Reverse(_entries)
                .Where(entry => userId is null || entry.UserId == userId)
                .Where(entry => account is null || string.Equals(entry.Account, account, StringComparison.OrdinalIgnoreCase))];

            return new AuditPage([.. matching.Skip((page - 1) * PageSize).Take(PageSize)], matching.Count, page, PageSize);
        }
    }
}
