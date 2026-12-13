using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Presence.Steam.Insights;
using Presence.Users;

namespace Presence.Security;

/// <summary>
/// One API token as stored: the SHA-256 hash of its secret and the last
/// characters shown in the list, never the secret itself.
/// </summary>
internal sealed record ApiToken(
    string Id,
    string Name,
    string UserId,
    Role Role,
    string Stamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt,
    string Tail,
    byte[] TokenHash);

/// <summary>
/// API tokens for scripts. Like a session, a token is bound to its user's
/// security stamp: a new password, an admin reset, a role change or the
/// user's deletion ends every token of theirs at its next use.
/// </summary>
internal sealed class ApiTokenStore
{
    public const string Prefix = "prs_";

    private const int TokenBytes = 32;
    private const int TailLength = 4;

    /// <summary>How stale the stored last-use time may get: writing the file on every call would be wasted I/O.</summary>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    private static readonly int SecretLength = Prefix.Length + Base64Url.GetEncodedLength(TokenBytes);

    private readonly JsonStateFile<List<ApiToken>> _file;
    private readonly UserStore _users;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly List<ApiToken> _tokens;

    public ApiTokenStore(JsonStateFile<List<ApiToken>> file, UserStore users, TimeProvider time)
    {
        _file = file;
        _users = users;
        _time = time;
        _tokens = [.. file.Load().OfType<ApiToken>()
            .Where(token => token is { Id.Length: > 0, Name: not null, UserId.Length: > 0, Stamp.Length: > 0, Tail: not null, TokenHash.Length: > 0 })];
    }

    /// <summary>Issues a token for <paramref name="user"/> and returns its secret, which is never stored.</summary>
    public (string Secret, ApiToken Token) Create(UserRecord user, string name, Role role, TimeSpan lifetime)
    {
        string secret = Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        DateTimeOffset now = _time.GetUtcNow();
        ApiToken token = new(
            Guid.NewGuid().ToString("N"), name, user.Id, role, user.SecurityStamp, now, now + lifetime, null, secret[^TailLength..], Hash(secret));

        lock (_gate)
        {
            _tokens.RemoveAll(stored => LiveUserOf(stored, now) is null);
            _tokens.Add(token);
            _file.Save(_tokens);
        }

        return (secret, token);
    }

    /// <summary>The user and token behind a live secret, or null; a dead token is dropped on the way.</summary>
    public (UserRecord User, ApiToken Token)? Resolve(string secret)
    {
        // Bounded before hashing: a header of any length must not cost more than a valid one.
        if (secret.Length != SecretLength || !secret.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        DateTimeOffset now = _time.GetUtcNow();

        lock (_gate)
        {
            int index = IndexOf(Hash(secret));
            if (index < 0)
            {
                return null;
            }

            ApiToken token = _tokens[index];
            if (LiveUserOf(token, now) is not { } user)
            {
                _tokens.RemoveAt(index);
                _file.Save(_tokens);
                return null;
            }

            if (token.LastUsedAt is not { } lastUsed || now - lastUsed >= TouchInterval)
            {
                token = token with { LastUsedAt = now };
                _tokens[index] = token;
                _file.Save(_tokens);
            }

            return (user, token);
        }
    }

    /// <summary>Every live token, newest first.</summary>
    public IReadOnlyList<ApiToken> List()
    {
        DateTimeOffset now = _time.GetUtcNow();

        lock (_gate)
        {
            return [.. _tokens.Where(token => LiveUserOf(token, now) is not null).OrderByDescending(token => token.CreatedAt)];
        }
    }

    public bool Revoke(string id)
    {
        lock (_gate)
        {
            if (_tokens.RemoveAll(token => token.Id == id) == 0)
            {
                return false;
            }

            _file.Save(_tokens);
            return true;
        }
    }

    /// <summary>After a restore: the restored users may carry stamps that would bring revoked tokens back.</summary>
    public void RevokeAll()
    {
        lock (_gate)
        {
            _tokens.Clear();
            _file.Save(_tokens);
        }
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private UserRecord? LiveUserOf(ApiToken token, DateTimeOffset now) =>
        now < token.ExpiresAt
        && _users.FindById(token.UserId) is { } user
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(user.SecurityStamp), Encoding.UTF8.GetBytes(token.Stamp))
            ? user
            : null;

    /// <summary>Compares against every token, so the time spent does not depend on which one matches.</summary>
    private int IndexOf(byte[] hash)
    {
        int found = -1;

        for (int index = 0; index < _tokens.Count; index++)
        {
            if (CryptographicOperations.FixedTimeEquals(_tokens[index].TokenHash, hash))
            {
                found = index;
            }
        }

        return found;
    }
}
