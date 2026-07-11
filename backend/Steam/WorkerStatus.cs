namespace Presence.Steam;

public enum WorkerStatus
{
    Stopped,
    Connecting,
    Authenticating,
    InGame,
    Paused,
    InUseElsewhere,
    Error,
}
