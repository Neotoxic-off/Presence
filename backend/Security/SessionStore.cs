using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serilog;

namespace Presence.Security;

/// <summary>
/// Login sessions. The browser holds a random token; the disk keeps only its
/// SHA-256 hash and expiry, next to a hash of the admin key: a new key signs
/// every session out.
/// </summary>
internal sealed class SessionStore
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    private const int TokenBytes = 32;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly byte[] _adminKeyHash;
    private readonly List<StoredSession> _sessions;

    public SessionStore(string path, string adminKey, TimeProvider time, ILogger logger)
    {
        _path = path;
        _time = time;
        _logger = logger;
        _adminKeyHash = Hash(adminKey);

        SessionFile? stored = Load();
        if (stored is not null && CryptographicOperations.FixedTimeEquals(stored.AdminKeyHash, _adminKeyHash))
        {
            _sessions = stored.Sessions;
            return;
        }

        if (stored is not null)
        {
            _logger.Information("ADMIN_KEY changed: every session is signed out");
        }

        _sessions = [];
        Save();
    }

    /// <summary>Starts a session and returns its token, which is never stored.</summary>
    public string Create()
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        DateTimeOffset now = _time.GetUtcNow();

        lock (_gate)
        {
            _sessions.RemoveAll(session => session.ExpiresAt <= now);
            _sessions.Add(new StoredSession(Hash(token), now + Lifetime));
            Save();
        }

        return token;
    }

    public bool IsValid(string token)
    {
        byte[] hash = Hash(token);
        DateTimeOffset now = _time.GetUtcNow();

        lock (_gate)
        {
            // Compares against every session, so the time spent does not depend on which one matches.
            bool found = false;
            foreach (StoredSession session in _sessions)
            {
                found |= CryptographicOperations.FixedTimeEquals(session.TokenHash, hash) && session.ExpiresAt > now;
            }

            return found;
        }
    }

    public void Revoke(string token)
    {
        byte[] hash = Hash(token);

        lock (_gate)
        {
            if (_sessions.RemoveAll(session => CryptographicOperations.FixedTimeEquals(session.TokenHash, hash)) > 0)
            {
                Save();
            }
        }
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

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

            File.WriteAllText(_path, JsonSerializer.Serialize(new SessionFile(_adminKeyHash, _sessions), JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not persist session store {Path}; sessions last until restart", _path);
        }
    }

    private sealed record SessionFile(byte[] AdminKeyHash, List<StoredSession> Sessions);

    private sealed record StoredSession(byte[] TokenHash, DateTimeOffset ExpiresAt);
}
