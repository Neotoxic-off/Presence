using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace Presence.Users;

/// <summary>
/// The one-time code that guards the creation of the first admin. It lives in
/// memory only and is written to the container log: whoever reads the logs
/// owns the instance anyway. A restart issues a new one until an admin exists.
/// </summary>
internal sealed class BootstrapCode
{
    /// <summary>Crockford-like: no 0/O, 1/I/L, so it reads back from a log without doubt.</summary>
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    private const int Groups = 6;
    private const int GroupLength = 4;
    private const int MaxInputLength = 128;

    private readonly Lock _gate = new();
    private byte[]? _hash;

    /// <summary>Replaces any previous code; about 118 bits of entropy.</summary>
    public string Issue()
    {
        string code = string.Join('-', Enumerable.Range(0, Groups)
            .Select(_ => RandomNumberGenerator.GetString(Alphabet, GroupLength)));

        lock (_gate)
        {
            _hash = Hash(code);
        }

        return code;
    }

    /// <summary>Dashes, spaces and case do not matter; false when no code is open.</summary>
    public bool Matches(string? code)
    {
        if (code is not { Length: <= MaxInputLength })
        {
            return false;
        }

        byte[] provided = Hash(code);

        lock (_gate)
        {
            return _hash is not null && CryptographicOperations.FixedTimeEquals(_hash, provided);
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _hash = null;
        }
    }

    /// <summary>At start-up, while no user exists: a fresh code, in a banner nobody can miss.</summary>
    public void IssueAndLogIfNeeded(UserStore users, ILogger logger)
    {
        if (!users.IsEmpty)
        {
            return;
        }

        string rule = new('=', 64);
        logger.Warning(
            "{Rule}\n  No Presence user exists yet. Open the web UI and create the first admin\n  with this one-time setup code (a restart issues a new one):\n\n      {Code}\n\n{Rule}",
            rule,
            Issue(),
            rule);
    }

    private static byte[] Hash(string code)
    {
        string normalized = string.Concat(code.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        return SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
    }
}
