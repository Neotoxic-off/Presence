using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Presence.Users;
using Serilog;

namespace Presence.Security;

/// <summary>
/// One live session as its user sees it. <paramref name="Id"/> names it
/// without being its token; <paramref name="Device"/> is the browser's
/// User-Agent at sign-in, null when it sent none.
/// </summary>
internal sealed record SessionView(string Id, string? Device, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool Current);

/// <summary>
/// Login sessions. The browser holds a random token; the disk keeps only its
/// SHA-256 hash, the user it belongs to and that user's security stamp at
/// sign-in. A new password or role renews the stamp, and a deleted user has
/// none: either way every older session stops at its next request.
/// </summary>
internal sealed class SessionStore
{
    /// <summary>Signed out after this long without a request.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromDays(7);

    /// <summary>Signed out this long after sign-in, active or not.</summary>
    public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromDays(30);

    /// <summary>How stale the stored last-seen time may get: writing the file on every request would be wasted I/O.</summary>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    private const int TokenBytes = 32;
    private const int IdBytes = 8;

    /// <summary>A longer User-Agent is cut: it is only a label.</summary>
    public const int MaxDeviceLength = 200;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly UserStore _users;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly List<StoredSession> _sessions;
    private readonly Dictionary<string, DateTimeOffset> _lastSignIns;

    public SessionStore(string path, UserStore users, TimeProvider time, ILogger logger)
    {
        _path = path;
        _users = users;
        _time = time;
        _logger = logger;

        SessionFile? file = Load();

        // Sessions of the old admin-key login carry no user: they are dropped.
        _sessions = [.. (file?.Sessions ?? []).OfType<StoredSession>()
            .Where(session => session is { TokenHash.Length: > 0, UserId.Length: > 0, Stamp.Length: > 0 })];

        // A file saved before sign-in times were kept gets them from its sessions; a deleted user's time is dropped.
        _lastSignIns = (file?.LastSignIns ?? new())
            .Concat(_sessions.Select(session => KeyValuePair.Create(session.UserId, session.CreatedAt)))
            .Where(pair => users.FindById(pair.Key) is not null)
            .GroupBy(pair => pair.Key)
            .ToDictionary(group => group.Key, group => group.Max(pair => pair.Value));
    }

    /// <summary>Starts a session for <paramref name="user"/> and returns its token, which is never stored.</summary>
    public string Create(UserRecord user, string? device = null)
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        DateTimeOffset now = _time.GetUtcNow();
        string? label = string.IsNullOrWhiteSpace(device) ? null : device[..Math.Min(device.Length, MaxDeviceLength)];

        lock (_gate)
        {
            _sessions.RemoveAll(session => !IsLive(session, now));
            _sessions.Add(new StoredSession(Hash(token), user.Id, user.SecurityStamp, now, now, label));
            _lastSignIns[user.Id] = now;
            Save();
        }

        return token;
    }

    /// <summary>When <paramref name="userId"/> last signed in, kept after the session ends; null if they never did.</summary>
    public DateTimeOffset? LastSignInOf(string userId)
    {
        lock (_gate)
        {
            return _lastSignIns.TryGetValue(userId, out DateTimeOffset signedInAt) ? signedInAt : null;
        }
    }

    /// <summary>The sessions still signed in: expired, idle or revoked-by-stamp ones do not count.</summary>
    public int ActiveCount()
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            return _sessions.Count(session => IsLive(session, now));
        }
    }

    /// <summary>The user behind a live session, or null; a dead session is dropped on the way.</summary>
    public UserRecord? Resolve(string token)
    {
        DateTimeOffset now = _time.GetUtcNow();

        lock (_gate)
        {
            int index = IndexOf(token);
            if (index < 0)
            {
                return null;
            }

            StoredSession session = _sessions[index];
            if (!IsLive(session, now))
            {
                _sessions.RemoveAt(index);
                Save();
                return null;
            }

            if (now - session.LastSeenAt >= TouchInterval)
            {
                _sessions[index] = session with { LastSeenAt = now };
                Save();
            }

            return _users.FindById(session.UserId);
        }
    }

    /// <summary>The live sessions of <paramref name="userId"/>, most recently used first; <paramref name="token"/>'s is marked current.</summary>
    public IReadOnlyList<SessionView> ListFor(string userId, string token)
    {
        DateTimeOffset now = _time.GetUtcNow();
        byte[] current = Hash(token);

        lock (_gate)
        {
            return [.. _sessions
                .Where(session => session.UserId == userId && IsLive(session, now))
                .OrderByDescending(session => session.LastSeenAt)
                .Select(session => new SessionView(
                    IdOf(session),
                    session.Device,
                    session.CreatedAt,
                    session.LastSeenAt,
                    CryptographicOperations.FixedTimeEquals(session.TokenHash, current)))];
        }
    }

    /// <summary>Ends the session <paramref name="id"/> of <paramref name="userId"/>; false when they have none by that id.</summary>
    public bool RevokeById(string userId, string id)
    {
        lock (_gate)
        {
            int removed = _sessions.RemoveAll(session => session.UserId == userId && IdOf(session) == id);
            if (removed > 0)
            {
                Save();
            }

            return removed > 0;
        }
    }

    /// <summary>Ends every session of <paramref name="userId"/> but <paramref name="token"/>'s: "sign out everywhere else".</summary>
    public void RevokeOthersOf(string userId, string token)
    {
        byte[] current = Hash(token);

        lock (_gate)
        {
            _sessions.RemoveAll(session => session.UserId == userId && !CryptographicOperations.FixedTimeEquals(session.TokenHash, current));
            Save();
        }
    }

    public void Revoke(string token)
    {
        lock (_gate)
        {
            int index = IndexOf(token);
            if (index >= 0)
            {
                _sessions.RemoveAt(index);
                Save();
            }
        }
    }

    /// <summary>
    /// After a restore: older users carry older stamps, which would bring back
    /// sessions revoked since. Only the session of the person restoring survives.
    /// </summary>
    public void RevokeAllExcept(string token)
    {
        lock (_gate)
        {
            int index = IndexOf(token);
            StoredSession[] kept = index >= 0 ? [_sessions[index]] : [];
            _sessions.Clear();
            _sessions.AddRange(kept);
            Save();
        }
    }

    /// <summary>
    /// Runs <paramref name="change"/>, the user's own password change, and
    /// moves this one session onto the new stamp: the person typing stays
    /// signed in, every other session of theirs ends. Both happen under the
    /// lock: a request of this session resolved in between would see the new
    /// stamp on the old session and end it.
    /// </summary>
    public (UserChange Change, UserRecord? User) Rebind(string token, Func<(UserChange Change, UserRecord? User)> change)
    {
        lock (_gate)
        {
            (UserChange Change, UserRecord? User) result = change();
            int index = IndexOf(token);
            if (result is { Change: UserChange.Done, User: { } user } && index >= 0 && _sessions[index].UserId == user.Id)
            {
                _sessions[index] = _sessions[index] with { Stamp = user.SecurityStamp };
                Save();
            }

            return result;
        }
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    /// <summary>The start of the token's hash: names the session, and cannot be turned back into the token.</summary>
    private static string IdOf(StoredSession session) => Convert.ToHexStringLower(session.TokenHash.AsSpan(0, IdBytes));

    /// <summary>The id of <paramref name="token"/>'s session, as <see cref="ListFor"/> names it.</summary>
    public static string IdOfToken(string token) => Convert.ToHexStringLower(Hash(token).AsSpan(0, IdBytes));

    private bool IsLive(StoredSession session, DateTimeOffset now) =>
        now < session.CreatedAt + AbsoluteLifetime
        && now < session.LastSeenAt + IdleTimeout
        && _users.FindById(session.UserId) is { } user
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(user.SecurityStamp), Encoding.UTF8.GetBytes(session.Stamp));

    /// <summary>Compares against every session, so the time spent does not depend on which one matches.</summary>
    private int IndexOf(string token)
    {
        byte[] hash = Hash(token);
        int found = -1;

        for (int index = 0; index < _sessions.Count; index++)
        {
            if (CryptographicOperations.FixedTimeEquals(_sessions[index].TokenHash, hash))
            {
                found = index;
            }
        }

        return found;
    }

    private SessionFile? Load()
    {
        try
        {
            using FileStream stream = File.OpenRead(_path);
            return JsonSerializer.Deserialize<SessionFile>(stream, JsonOptions);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fail closed: an unreadable store signs everyone out.
            _logger.Error(exception, "Could not read session store {Path}, starting with no sessions", _path);
            return null;
        }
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

            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(new SessionFile(_sessions, _lastSignIns), JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not persist session store {Path}; sessions last until restart", _path);
        }
    }

    private sealed record SessionFile(IReadOnlyList<StoredSession?>? Sessions, Dictionary<string, DateTimeOffset>? LastSignIns = null);

    private sealed record StoredSession(
        byte[] TokenHash, string UserId, string Stamp, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, string? Device = null);
}
