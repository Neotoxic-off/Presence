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

    /// <summary>
    /// Hours of "human" downtime per day (sleep window + random breaks).
    /// 0 disables humanization: the presence runs 24/7.
    /// </summary>
    public double HumanizeHoursPerDay { get; init; }

    /// <summary>
    /// Weekly emulation schedule: 168 chars ('1' = emulate, '0' = pause),
    /// indexed by UTC hour with .NET day order (Sunday = day 0).
    /// Null = always on.
    /// </summary>
    public string? WeeklySchedule { get; init; }

    /// <summary>Steam Guard TOTP shared secret (base64, from a maFile). Null = manual codes.</summary>
    public string? SharedSecret { get; init; }

    /// <summary>Target emulated hours on the current app; the worker stops when reached. 0 = no goal.</summary>
    public double GoalHours { get; init; }
}
