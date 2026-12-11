namespace Presence.Accounts;

/// <summary>
/// One managed Steam account: credentials, the single app it announces,
/// and whether it starts automatically with the application.
/// </summary>
internal sealed record AccountRecord
{
    public const string UsernameError = "username must be 3-64 letters, digits, '_' or '-'";

    public required string Username { get; init; }

    /// <summary>
    /// Steam logins are 3-64 chars of letters, digits, '_' or '-'. The name also
    /// becomes a file name (the refresh token), so nothing else may get in.
    /// </summary>
    public static bool IsValidUsername(string value) =>
        value.Length is >= 3 and <= 64
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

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

    /// <summary>
    /// Discord webhook for this account only; null falls back to the global
    /// DISCORD_WEBHOOK_URL. Encrypted at rest like the other secrets — the URL
    /// is a bearer credential.
    /// </summary>
    public string? DiscordWebhookUrl { get; init; }

    /// <summary>
    /// Target emulated hours on the primary app. Kept as the legacy single-goal
    /// field; <see cref="GoalHoursByApp"/> is the source of truth when it holds
    /// an entry for the app.
    /// </summary>
    public double GoalHours { get; init; }

    /// <summary>
    /// Target emulated hours per announced app (app id → hours). An app that
    /// reaches its goal stops being announced; the worker stops once every
    /// announced app is done. Absent or 0 = farm forever.
    /// </summary>
    public IReadOnlyDictionary<uint, double> GoalHoursByApp { get; init; } =
        new Dictionary<uint, double>();

    /// <summary>Goal of one app in hours, 0 when it has none.</summary>
    public double GoalFor(uint appId) =>
        GoalHoursByApp.TryGetValue(appId, out double hours) && hours > 0
            ? hours
            : appId == AppId ? GoalHours : 0;

    /// <summary>
    /// Api name of the achievement being chased on <see cref="AppId"/>, shown
    /// front and center on the profile. Null = none picked.
    /// </summary>
    public string? PinnedAchievement { get; init; }

    /// <summary>
    /// Text shown on the profile as the game being played, sent alongside the
    /// real apps so their playtime still accrues. Null = off.
    /// </summary>
    public string? CustomGameTitle { get; init; }

    /// <summary>
    /// Card-drop farming: while on, the games with trading cards left to drop
    /// are announced instead of the configured ones and their goals.
    /// </summary>
    public bool FarmCards { get; init; }
}
