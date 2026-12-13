namespace Presence.Steam;

/// <summary>
/// License requests each account may still send in the last hour. Steam
/// rate-limits licenses, so a batch of free DLC goes out at most
/// <see cref="PerHour"/> an hour per account and the rest waits.
/// </summary>
internal sealed class LicenseBudget(TimeProvider clock)
{
    public const int PerHour = 40;

    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<DateTimeOffset>> _sent = new(StringComparer.OrdinalIgnoreCase);

    public int Remaining(string username)
    {
        lock (_gate)
        {
            return PerHour - Recent(username).Count;
        }
    }

    /// <summary>When the next request frees up; null while some are left.</summary>
    public DateTimeOffset? ResumesAt(string username)
    {
        lock (_gate)
        {
            List<DateTimeOffset> recent = Recent(username);
            return recent.Count < PerHour ? null : recent.Min() + Window;
        }
    }

    /// <summary>
    /// Spends up to <paramref name="wanted"/> requests, never the last
    /// <paramref name="reserve"/> ones; answers how many may go out now.
    /// </summary>
    public int Take(string username, int wanted, int reserve = 0)
    {
        lock (_gate)
        {
            List<DateTimeOffset> recent = Recent(username);
            int granted = Math.Clamp(wanted, 0, Math.Max(0, PerHour - reserve - recent.Count));
            recent.AddRange(Enumerable.Repeat(clock.GetUtcNow(), granted));
            return granted;
        }
    }

    /// <summary>The account's requests of the last hour. Call under <see cref="_gate"/>.</summary>
    private List<DateTimeOffset> Recent(string username)
    {
        if (!_sent.TryGetValue(username, out List<DateTimeOffset>? sent))
        {
            sent = [];
            _sent[username] = sent;
        }

        DateTimeOffset now = clock.GetUtcNow();
        sent.RemoveAll(at => now - at >= Window);
        return sent;
    }
}
