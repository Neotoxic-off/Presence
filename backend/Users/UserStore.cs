using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Presence.Security;
using Serilog;

namespace Presence.Users;

internal enum UserChange
{
    Done,
    NotFound,
    UsernameTaken,
    LastAdmin,
    Closed,
    NotSaved,
}

/// <summary>
/// The people who sign in, in users.json in the data volume: password hashes
/// only, never a password. Also keeps the fingerprint of the last
/// RESET_ADMIN_PASSWORD applied, so a restart does not reset again.
/// </summary>
internal sealed class UserStore
{
    private const int StampBytes = 16;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private UsersFile _file;

    /// <exception cref="InvalidOperationException">users.json exists but is unreadable or invalid: no one could sign in safely.</exception>
    public UserStore(string path, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _clock = clock;
        _logger = logger;
        _file = Load();
    }

    public bool IsEmpty
    {
        get
        {
            lock (_gate)
            {
                return _file.Users.Count == 0;
            }
        }
    }

    public string? ResetFingerprint
    {
        get
        {
            lock (_gate)
            {
                return _file.ResetFingerprint;
            }
        }
    }

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<UserRecord> GetAll()
    {
        lock (_gate)
        {
            return [.. _file.Users];
        }
    }

    public UserRecord? FindById(string id)
    {
        lock (_gate)
        {
            return _file.Users.FirstOrDefault(user => user.Id == id);
        }
    }

    public UserRecord? FindByUsername(string username)
    {
        lock (_gate)
        {
            return _file.Users.FirstOrDefault(user => SameName(user.Username, username));
        }
    }

    /// <summary><paramref name="expiresAfter"/>: how long the password signs in unless changed; null for no limit.</summary>
    public (UserChange Change, UserRecord? User) Add(
        string username,
        string passwordHash,
        Role role,
        IReadOnlyList<string> accounts,
        bool mustChangePassword,
        TimeSpan? expiresAfter = null)
    {
        lock (_gate)
        {
            return AddLocked(username, passwordHash, role, accounts, mustChangePassword, expiresAfter);
        }
    }

    /// <summary>The bootstrap: succeeds once, while no user exists, so two racing setups cannot both win.</summary>
    public (UserChange Change, UserRecord? User) AddFirstAdmin(string username, string passwordHash)
    {
        lock (_gate)
        {
            return _file.Users.Count > 0
                ? (UserChange.Closed, null)
                : AddLocked(username, passwordHash, Role.Admin, [], mustChangePassword: false, expiresAfter: null);
        }
    }

    /// <summary>New hash and stamp: every session of the user ends. <paramref name="expiresAfter"/> as in <see cref="Add"/>.</summary>
    public UserChange SetPassword(
        string id, string passwordHash, bool mustChangePassword, string? resetFingerprint = null, TimeSpan? expiresAfter = null)
    {
        lock (_gate)
        {
            if (FindLocked(id) is null)
            {
                return UserChange.NotFound;
            }

            DateTimeOffset now = _clock.GetUtcNow();
            UsersFile changed = Replace(id, user => user with
            {
                PasswordHash = passwordHash,
                MustChangePassword = mustChangePassword,
                TemporaryPasswordExpiresAt = now + expiresAfter,
                SecurityStamp = NewStamp(),
                UpdatedAt = now,
            });

            return Commit(resetFingerprint is null ? changed : changed with { ResetFingerprint = resetFingerprint });
        }
    }

    /// <summary>
    /// The user's own change: committed only while the stamp is still <paramref name="verifiedStamp"/>,
    /// so a reset or role change since the current password was checked wins (NotFound).
    /// </summary>
    public (UserChange Change, UserRecord? User) ChangeOwnPassword(string id, string verifiedStamp, string passwordHash)
    {
        lock (_gate)
        {
            if (FindLocked(id) is not { } user || user.SecurityStamp != verifiedStamp)
            {
                return (UserChange.NotFound, null);
            }

            UserChange change = Commit(Replace(id, existing => existing with
            {
                PasswordHash = passwordHash,
                MustChangePassword = false,
                TemporaryPasswordExpiresAt = null,
                SecurityStamp = NewStamp(),
                UpdatedAt = _clock.GetUtcNow(),
            }));

            return (change, change == UserChange.Done ? FindLocked(id) : null);
        }
    }

    /// <summary>A new role also renews the stamp; linked accounts alone do not (they are read on every request).</summary>
    public UserChange Update(string id, Role role, IReadOnlyList<string> accounts)
    {
        lock (_gate)
        {
            if (FindLocked(id) is not { } user)
            {
                return UserChange.NotFound;
            }

            if (user.Role == Role.Admin && role != Role.Admin && IsLastAdmin(user))
            {
                return UserChange.LastAdmin;
            }

            return Commit(Replace(id, existing => existing with
            {
                Role = role,
                Accounts = role == Role.Visitor ? accounts : [],
                SecurityStamp = role == existing.Role ? existing.SecurityStamp : NewStamp(),
                UpdatedAt = _clock.GetUtcNow(),
            }));
        }
    }

    /// <summary>True once a temporary password with a time limit is past it: it no longer signs in.</summary>
    public bool HasExpiredPassword(UserRecord user) => user.TemporaryPasswordExpiresAt <= _clock.GetUtcNow();

    public UserChange Delete(string id)
    {
        lock (_gate)
        {
            if (FindLocked(id) is not { } user)
            {
                return UserChange.NotFound;
            }

            return user.Role == Role.Admin && IsLastAdmin(user)
                ? UserChange.LastAdmin
                : Commit(_file with { Users = [.. _file.Users.Where(other => other.Id != id)] });
        }
    }

    /// <summary>A deleted Steam account leaves every visitor's list, so a later account of the same name is not shared by accident.</summary>
    public void UnlinkAccount(string username)
    {
        lock (_gate)
        {
            if (!_file.Users.Any(user => user.Accounts.Any(account => SameName(account, username))))
            {
                return;
            }

            Commit(_file with
            {
                Users = [.. _file.Users.Select(user => user with
                {
                    Accounts = [.. user.Accounts.Where(account => !SameName(account, username))],
                })],
            });
        }
    }

    /// <summary>Re-reads the file after a restore replaced it; the applied reset fingerprint is this instance's, not the backup's.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            string? fingerprint = _file.ResetFingerprint;
            _file = Load() with { ResetFingerprint = fingerprint };
            Save(_file);
        }
    }

    /// <summary>Why <paramref name="json"/> cannot be the user list, or null. A restore needs at least one admin.</summary>
    public static string? Problem(string json, bool allowEmpty)
    {
        try
        {
            return Problem(JsonSerializer.Deserialize<UsersFile>(json, JsonOptions), allowEmpty);
        }
        catch (JsonException exception)
        {
            return $"not valid JSON: {exception.Message}";
        }
    }

    private static string? Problem(UsersFile? file, bool allowEmpty)
    {
        if (file?.Users is not { } users || users.Any(user => user is null))
        {
            return "expected {\"users\": [...]}";
        }

        if (users.FirstOrDefault(user => !IsWellFormed(user)) is { } broken)
        {
            return $"user '{broken.Username}' has a missing or invalid field";
        }

        if (users.DistinctBy(user => user.Username, StringComparer.OrdinalIgnoreCase).Count() != users.Count
            || users.DistinctBy(user => user.Id).Count() != users.Count)
        {
            return "two users share a username or an id";
        }

        if (users.Count == 0)
        {
            return allowEmpty ? null : "it holds no user";
        }

        return users.Any(user => user.Role == Role.Admin) ? null : "it holds no admin";
    }

    private static bool IsWellFormed(UserRecord user) =>
        !string.IsNullOrEmpty(user.Id)
        && UserRules.IsValidUsername(user.Username)
        && PasswordHasher.IsWellFormed(user.PasswordHash)
        && Enum.IsDefined(user.Role)
        && user.Accounts is { Count: <= UserRules.MaxLinkedAccounts } accounts
        && accounts.All(account => !string.IsNullOrWhiteSpace(account))
        && !string.IsNullOrEmpty(user.SecurityStamp);

    private static bool SameName(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static string NewStamp() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(StampBytes));

    private (UserChange Change, UserRecord? User) AddLocked(
        string username,
        string passwordHash,
        Role role,
        IReadOnlyList<string> accounts,
        bool mustChangePassword,
        TimeSpan? expiresAfter)
    {
        if (_file.Users.Any(user => SameName(user.Username, username)))
        {
            return (UserChange.UsernameTaken, null);
        }

        DateTimeOffset now = _clock.GetUtcNow();
        UserRecord added = new(
            Guid.NewGuid().ToString("N"),
            username,
            passwordHash,
            role,
            role == Role.Visitor ? accounts : [],
            NewStamp(),
            now,
            now,
            mustChangePassword,
            now + expiresAfter);

        UserChange change = Commit(_file with { Users = [.. _file.Users, added] });
        return (change, change == UserChange.Done ? added : null);
    }

    private UserRecord? FindLocked(string id) => _file.Users.FirstOrDefault(user => user.Id == id);

    private bool IsLastAdmin(UserRecord user) => !_file.Users.Any(other => other.Id != user.Id && other.Role == Role.Admin);

    private UsersFile Replace(string id, Func<UserRecord, UserRecord> change) =>
        _file with { Users = [.. _file.Users.Select(user => user.Id == id ? change(user) : user)] };

    /// <summary>Takes the change only once it is on disk: a user list that lives in memory alone would vanish on restart.</summary>
    private UserChange Commit(UsersFile changed)
    {
        if (!Save(changed))
        {
            return UserChange.NotSaved;
        }

        _file = changed;
        return UserChange.Done;
    }

    private UsersFile Load()
    {
        string json;
        try
        {
            json = File.ReadAllText(_path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new UsersFile([], null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Could not read the user list {_path}: {exception.Message}", exception);
        }

        if (Problem(json, allowEmpty: true) is { } problem)
        {
            throw new InvalidOperationException($"The user list {_path} is invalid ({problem}); fix it or restore a backup");
        }

        return JsonSerializer.Deserialize<UsersFile>(json, JsonOptions) ?? new UsersFile([], null);
    }

    private bool Save(UsersFile file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(file, JsonOptions));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not write the user list {Path}", _path);
            return false;
        }
    }

    private sealed record UsersFile(IReadOnlyList<UserRecord> Users, string? ResetFingerprint);
}
