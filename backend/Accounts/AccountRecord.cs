namespace Presence.Accounts;

/// <summary>
/// One managed Steam account: credentials, the single app it announces,
/// and whether it starts automatically with the application.
/// </summary>
public sealed record AccountRecord
{
    public required string Username { get; init; }

    public string? Password { get; init; }

    public string? GuardCode { get; init; }

    /// <summary>Announced app. 0 = not configured yet; the worker refuses to start.</summary>
    public uint AppId { get; init; }

    /// <summary>
    /// Additional app ids announced alongside <see cref="AppId"/>. Steam credits
    /// playtime on every announced game; stats and the goal track the primary one.
    /// </summary>
    public IReadOnlyList<uint> ExtraAppIds { get; init; } = [];

    /// <summary>Display name of the announced app, captured from the game search.</summary>
    public string? GameName { get; init; }

    public bool AutoStart { get; init; } = true;

    /// <summary>
    /// Hours of "human" downtime per day (sleep window + random breaks).
    /// 0 disables humanization: the presence runs 24/7.
    /// Only used when <see cref="Profile"/> is <see cref="BehaviorProfile.Custom"/>.
    /// </summary>
    public double HumanizeHoursPerDay { get; init; }

    /// <summary>Play-schedule personality; non-Custom profiles ignore HumanizeHoursPerDay.</summary>
    public BehaviorProfile Profile { get; init; } = BehaviorProfile.Custom;

    /// <summary>
    /// Optional rich presence key/values uploaded while in-game (game-specific
    /// tokens, e.g. steam_display / status). Null or empty = none.
    /// </summary>
    public IReadOnlyDictionary<string, string>? RichPresence { get; init; }

    /// <summary>Steam Guard TOTP shared secret (base64, from a maFile). Null = manual codes.</summary>
    public string? SharedSecret { get; init; }

    /// <summary>Target emulated hours on the current app; the worker stops when reached. 0 = no goal.</summary>
    public double GoalHours { get; init; }

    /// <summary>
    /// Api name of the achievement being chased on <see cref="AppId"/>, shown
    /// front and center on the profile. Null = none picked.
    /// </summary>
    public string? PinnedAchievement { get; init; }
}
