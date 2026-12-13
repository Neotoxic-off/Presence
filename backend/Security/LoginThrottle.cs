using System.Net;
using System.Net.Sockets;
using Presence.Users;
using Serilog;

namespace Presence.Security;

/// <summary>
/// Slows down guessing without locking anyone out. Failures count per username,
/// from any client, and per client, across names. Past the free failures each one
/// doubles the wait before the next try, up to <see cref="MaxDelay"/>: the right
/// password always gets in once the wait is over. A client is its IPv4 address or
/// its IPv6 /64, the block one home or server gets.
/// </summary>
internal sealed class LoginThrottle(TimeProvider time, ILogger logger)
{
    public const int FreeFailuresPerName = 5;
    public const int FreeFailuresPerClient = 20;

    public const string SignIn = "sign-in";
    public const string SetupCode = "setup code";
    public const string ApiToken = "API token";

    /// <summary>Short enough that a guesser holding the name costs its owner a minute at most.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(1);

    /// <summary>A name or client quiet this long starts again from zero.</summary>
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(1);

    private const int PruneAbove = 10_000;
    private const int MaxDoublings = 10;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Failures> _failures = [];

    /// <summary>How long <paramref name="name"/> on <paramref name="client"/> must wait before its next try.</summary>
    public TimeSpan WaitFor(string? name, string? client, string what = SignIn) => Wait(NameKey(what, name), name, client, what);

    /// <summary>For a credential that names no one (an API token): the client's failures alone.</summary>
    public TimeSpan WaitForClient(string? client, string what) => Wait(null, null, client, what);

    public void RecordFailure(string? name, string? client, string what = SignIn) => Record(NameKey(what, name), name, client, what);

    public void RecordClientFailure(string? client, string what) => Record(null, null, client, what);

    private TimeSpan Wait(string? nameKey, string? name, string? client, string what)
    {
        DateTimeOffset now = time.GetUtcNow();
        TimeSpan wait;

        lock (_gate)
        {
            wait = Max(
                nameKey is null ? TimeSpan.Zero : WaitOf(nameKey, FreeFailuresPerName, now),
                WaitOf(ClientKey(client), FreeFailuresPerClient, now));
        }

        if (wait > TimeSpan.Zero)
        {
            logger.Warning(
                "Sign-in slowed down for {Name} from {Client}: {Seconds} s to wait ({What:l})",
                LoggedName(name), LoggedClient(client), Math.Ceiling(wait.TotalSeconds), what);
        }

        return wait;
    }

    private void Record(string? nameKey, string? name, string? client, string what)
    {
        DateTimeOffset now = time.GetUtcNow();

        lock (_gate)
        {
            if (nameKey is not null)
            {
                Count(nameKey, now);
            }

            Count(ClientKey(client), now);

            if (_failures.Count > PruneAbove)
            {
                foreach (string key in _failures.Where(pair => now - pair.Value.Last >= ForgetAfter).Select(pair => pair.Key).ToList())
                {
                    _failures.Remove(key);
                }
            }
        }

        logger.Warning("Failed {What:l} for {Name} from {Client}", what, LoggedName(name), LoggedClient(client));
    }

    /// <summary>The name's owner got in: its failures are forgotten, the client's stay.</summary>
    public void RecordSuccess(string? name, string what = SignIn)
    {
        lock (_gate)
        {
            _failures.Remove(NameKey(what, name));
        }
    }

    /// <summary>The bucket a client address counts in: IPv4 whole, IPv6 by /64, anything else shared.</summary>
    public static string ClientOf(string? address)
    {
        if (!IPAddress.TryParse(address, out IPAddress? parsed))
        {
            return "unknown";
        }

        if (parsed.IsIPv4MappedToIPv6)
        {
            return parsed.MapToIPv4().ToString();
        }

        if (parsed.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return parsed.ToString();
        }

        byte[] bytes = parsed.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    private static string NameKey(string what, string? name) =>
        $"{what}|{(UserRules.IsValidUsername(name) ? name.ToUpperInvariant() : "?")}";

    private static string ClientKey(string? client) => $"client|{ClientOf(client)}";

    private static string LoggedName(string? name) => name switch
    {
        null => "(none)",
        _ when UserRules.IsValidUsername(name) => name,
        _ => "(invalid name)",
    };

    private static string LoggedClient(string? client) =>
        IPAddress.TryParse(client, out IPAddress? parsed) ? parsed.ToString() : "unknown";

    private static TimeSpan Max(TimeSpan first, TimeSpan second) => first > second ? first : second;

    private TimeSpan WaitOf(string key, int free, DateTimeOffset now)
    {
        if (!_failures.TryGetValue(key, out Failures failures) || failures.Count < free)
        {
            return TimeSpan.Zero;
        }

        var delay = TimeSpan.FromSeconds(Math.Pow(2, Math.Min(failures.Count - free, MaxDoublings)));
        TimeSpan left = failures.Last + (delay < MaxDelay ? delay : MaxDelay) - now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private void Count(string key, DateTimeOffset now)
    {
        int before = _failures.TryGetValue(key, out Failures failures) && now - failures.Last < ForgetAfter ? failures.Count : 0;
        _failures[key] = new Failures(before + 1, now);
    }

    private readonly record struct Failures(int Count, DateTimeOffset Last);
}
