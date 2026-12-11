using Presence.Notifications;

namespace Presence.Steam;

/// <summary>
/// Who a notification is about, styled like a Steam profile card: the author
/// line links to the profile, and the avatar is always the thumbnail (Steam's
/// default avatar until the real one is known).
/// </summary>
internal sealed record PlayerCard(string Name, string? AvatarHash, ulong? SteamId64)
{
    public string AvatarUrl => SteamAvatars.UrlFor(AvatarHash);

    public DiscordNotifier.Embed Embed(
        string title,
        string description,
        uint color,
        string? imageUrl = null,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null,
        string? thumbnailUrl = null) =>
        new(
            title,
            description,
            color,
            ImageUrl: imageUrl,
            ThumbnailUrl: thumbnailUrl ?? AvatarUrl,
            Fields: fields,
            AuthorName: Name,
            AuthorAvatarUrl: AvatarUrl,
            AuthorUrl: SteamId64 is { } steamId ? $"https://steamcommunity.com/profiles/{steamId}" : null,
            Url: titleUrl);
}

/// <summary>Playtime of the primary app, as the stats fields show it.</summary>
internal sealed record PlaytimeSummary(
    uint AppId,
    string GameName,
    long EmulatedMinutes,
    long? SteamMinutes,
    int OtherApps,
    double GoalHours);

/// <summary>The links and fields the worker's Discord notifications are built from.</summary>
internal static class PresenceEmbeds
{
    private const int ProgressBarCells = 5;
    private const int MaxListedGames = 5;
    private const int MaxListedBurstNames = 10;

    public static string StoreUrlOf(uint appId) => $"https://store.steampowered.com/app/{appId}";

    public static string HeaderUrlOf(uint appId) =>
        $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/header.jpg";

    /// <summary>Public CDN URL of an achievement icon, for Discord thumbnails.</summary>
    public static string? AchievementIconUrl(uint appId, AchievementInfo achievement) =>
        achievement.Icon is { Length: > 0 } icon
            ? $"https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/{appId}/{icon}"
            : null;

    public static string FormatMinutes(long minutes) =>
        minutes < 60 ? $"{minutes} min" : $"{minutes / 60.0:0.#} h";

    public static string ProgressBar(double percent)
    {
        int filled = (int)Math.Round(Math.Clamp(percent, 0, 100) / (100 / ProgressBarCells));
        return new string('▰', filled) + new string('▱', ProgressBarCells - filled);
    }

    /// <summary>The first five games as store links, then how many more.</summary>
    public static string GameLinks(IReadOnlyList<uint> apps, Func<uint, string> nameOf) =>
        string.Join(", ", apps.Take(MaxListedGames).Select(appId => $"[{nameOf(appId)}]({StoreUrlOf(appId)})"))
        + (apps.Count > MaxListedGames ? $" *+{apps.Count - MaxListedGames} more*" : string.Empty);

    /// <summary>Game, emulated time, Steam's own playtime and, with a goal, its progress.</summary>
    public static List<(string Name, string Value)> StatsFields(PlaytimeSummary summary)
    {
        string game = $"[{summary.GameName}]({StoreUrlOf(summary.AppId)})";

        List<(string, string)> fields =
        [
            ("Game", summary.OtherApps > 0 ? $"{game} *+{summary.OtherApps} more*" : game),
            ("Emulated", $"**{FormatMinutes(summary.EmulatedMinutes)}**"),
            ("On Steam", summary.SteamMinutes is { } steam ? $"**{FormatMinutes(steam)}**" : "—"),
        ];

        if (summary.GoalHours > 0)
        {
            double percent = Math.Min(100, summary.EmulatedMinutes / (summary.GoalHours * 60) * 100);
            fields.Add(("Goal", $"{ProgressBar(percent)} {percent:0} % of {summary.GoalHours:0.#} h"));
        }

        return fields;
    }

    /// <summary>One embed per fresh unlock (one line for a burst), plus a 100 % embed once the set is complete.</summary>
    public static List<DiscordNotifier.Embed> Unlocks(UnlockReport report, PlayerCard card, uint appId, string gameName)
    {
        string storeUrl = StoreUrlOf(appId);
        (string, string) game = ("Game", $"[{gameName}]({storeUrl})");
        (string, string) progress = ("Progress", $"**{report.Unlocked} / {report.Total}** achievements");

        List<DiscordNotifier.Embed> embeds = report.IsBurst
            ?
            [
                card.Embed(
                    $"🏆 {report.Fresh.Count} achievements unlocked",
                    string.Join(", ", report.Fresh.Take(MaxListedBurstNames).Select(achievement => achievement.Name)),
                    DiscordNotifier.Pink,
                    fields: [game, progress],
                    titleUrl: storeUrl),
            ]
            : report.Fresh
                .Select(achievement => card.Embed(
                    $"🏆 {achievement.Name}",
                    achievement.Description ?? string.Empty,
                    DiscordNotifier.Pink,
                    fields: [game, ("Rarity", Rarity(achievement)), progress],
                    titleUrl: storeUrl,
                    thumbnailUrl: AchievementIconUrl(appId, achievement)))
                .ToList();

        if (report.IsComplete)
        {
            embeds.Add(card.Embed(
                "💯 100 % achievements",
                $"Every achievement of {gameName} is unlocked",
                DiscordNotifier.Green,
                HeaderUrlOf(appId),
                titleUrl: storeUrl));
        }

        return embeds;
    }

    private static string Rarity(AchievementInfo achievement) =>
        achievement.GlobalPercent is { } percent ? $"{percent:0.#} % of players" : "—";
}
