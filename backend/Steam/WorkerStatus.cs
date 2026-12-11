namespace Presence.Steam;

internal enum WorkerStatus
{
    Stopped,
    Connecting,
    Authenticating,
    InGame,
    Paused,
    PlayingElsewhere,
    InUseElsewhere,
    Error,
}
