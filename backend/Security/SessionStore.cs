using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Presence.Users;
using Serilog;

namespace Presence.Security;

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
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly UserStore _users;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly List<StoredSession> _sessions;

    public SessionStore(string path, UserStore users, TimeProvider time, ILogger logger)
    {
        _path = path;
        _users = users;
        _time = time;
        _logger = logger;

        // Sessions of the old admin-key login carry no user: they are dropped.
        _sessions = [.. (Load()?.Sessions ?? []).OfType<StoredSession>()
            .Where(session => session is { TokenHash.Length: > 0, UserId.Length: > 0, Stamp.Length: > 0 })];
    }

    /// <summary>Starts a session for <paramref name="user"/> and returns its token, which is never stored.</summary>
    public string Create(UserRecord user)
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        DateTimeOffset now = _time.GetUtcNow();

        lock (_gate)
        {
            _sessions.RemoveAll(session => !IsLive(session, now));
            _sessions.Add(new StoredSession(Hash(token), user.Id, user.SecurityStamp, now, now));
            Save();
        }

        return token;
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
    /// Moves this one session onto the user's new stamp after they changed
    /// their own password: the person typing stays signed in, every other
    /// session of theirs ends.
    /// </summary>
    public void Rebind(string token, UserRecord user)
    {
        lock (_gate)
        {
            int index = IndexOf(token);
            if (index >= 0 && _sessions[index].UserId == user.Id)
            {
                _sessions[index] = _sessions[index] with { Stamp = user.SecurityStamp };
                Save();
            }
        }
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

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

            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(new SessionFile(_sessions), JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not persist session store {Path}; sessions last until restart", _path);
        }
    }

    private sealed record SessionFile(IReadOnlyList<StoredSession?>? Sessions);

    private sealed record StoredSession(
        byte[] TokenHash, string UserId, string Stamp, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt);
}
