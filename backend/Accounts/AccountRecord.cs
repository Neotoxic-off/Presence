namespace Presence.Accounts;

/// <summary>
/// One managed Steam account: credentials, the single app it announces,
/// and whether it starts automatically with the application.
/// </summary>
public sealed record AccountRecord
{
    /// <summary>381210 = Dead by Daylight.</summary>
    public const uint DefaultAppId = 381210;

    public required string Username { get; init; }

    public string? Password { get; init; }

    public string? GuardCode { get; init; }

    public uint AppId { get; init; } = DefaultAppId;

    /// <summary>Display name of the announced app, captured from the game search.</summary>
    public string? GameName { get; init; }

    public bool AutoStart { get; init; } = true;
}
