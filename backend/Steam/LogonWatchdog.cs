namespace Presence.Steam;

/// <summary>
/// Calls <paramref name="onOverdue"/> when a logon has not succeeded in time.
/// SteamKit keeps the connection open after a refused or unanswered logon, and
/// sends no heartbeat before a successful one: without this, a session whose
/// server never hangs up waits forever.
/// </summary>
internal sealed class LogonWatchdog(TimeProvider clock, Action onOverdue)
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private ITimer? _timer;

    /// <summary>Gives the logon being sent its full time, whatever was left of an earlier one.</summary>
    public void Start()
    {
        Stop();
        _timer = clock.CreateTimer(_ => onOverdue(), null, Timeout, System.Threading.Timeout.InfiniteTimeSpan);
    }

    /// <summary>The logon succeeded, or its connection is gone.</summary>
    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
