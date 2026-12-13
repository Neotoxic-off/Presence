using System.Text.RegularExpressions;
using Presence.Notifications;
using Presence.Steam.Activity;

namespace Presence.Steam;

/// <summary>
/// Who a notification is about, styled like a Steam profile card: the author
/// line shows the avatar (Steam's default until the real one is known) and
/// links to the profile.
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
            ThumbnailUrl: thumbnailUrl,
            Fields: fields,
            AuthorName: Name,
            AuthorAvatarUrl: AvatarUrl,
            AuthorUrl: SteamId64 is { } steamId ? $"https://steamcommunity.com/profiles/{steamId}" : null,
            Url: titleUrl);
}

/// <summary>Playtime of the primary app, as the stats fields show it.</summary>
internal sealed record PlaytimeSummary(long EmulatedMinutes, long? SteamMinutes, double GoalHours);

/// <summary>
/// The links, fields and cards of the Discord notifications: a short plain
/// title, one sentence with links, numbers as inline fields, game art as the image.
/// </summary>
internal static partial class PresenceEmbeds
{
    private const string StorePage = "store page";

    private const int ProgressBarCells = 5;
    private const int MaxListedBurstNames = 10;

    /// <summary>Discord's limit of fields in one embed.</summary>
    private const int MaxFields = 25;

    public static string StoreUrlOf(uint appId) => $"https://store.steampowered.com/app/{appId}";

    /// <summary>The name is escaped: a game name an operator typed links nowhere but its store page.</summary>
    public static string StoreLink(uint appId, string name) => $"[{DiscordText.Escape(name)}]({StoreUrlOf(appId)})";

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

    /// <summary>"InvalidPassword" as "Invalid password": enum names read as plain words.</summary>
    public static string Humanize(string name)
    {
        string spaced = WordStart().Replace(name, " ");
        return spaced.Length == 0 ? spaced : spaced[..1] + spaced[1..].ToLowerInvariant();
    }

    /// <summary>"A", "A and B", "A, B and C".</summary>
    public static string JoinNames(IReadOnlyList<string> names) =>
        names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    /// <summary>Emulated time, Steam's own playtime and, with a goal, its progress.</summary>
    public static List<(string Name, string Value)> StatsFields(PlaytimeSummary summary)
    {
        List<(string, string)> fields =
        [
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

    /// <summary>The games a claim added, linked, with the first one's header art.</summary>
    public static DiscordNotifier.Embed LicensesAdded(PlayerCard card, IReadOnlyList<uint> appIds, Func<uint, string> nameOf)
    {
        string games = JoinNames([.. appIds.Select(appId => StoreLink(appId, nameOf(appId)))]);

        return card.Embed(
            appIds.Count == 1 ? "Free game added" : $"{appIds.Count} free games added",
            $"{games} {(appIds.Count == 1 ? "is" : "are")} now in the library.",
            DiscordNotifier.Green,
            HeaderUrlOf(appIds[0]),
            titleUrl: StoreUrlOf(appIds[0]));
    }

    /// <summary>One full-width field per refused game: its reason, the store page linked.</summary>
    public static DiscordNotifier.Embed LicensesNotAdded(
        PlayerCard card,
        IReadOnlyDictionary<uint, string> failures,
        Func<uint, string> nameOf)
    {
        DiscordNotifier.Embed embed = card.Embed(
            failures.Count == 1 ? "Free game not added" : $"{failures.Count} free games not added",
            failures.Count == 1 ? "Steam refused this claim." : "Steam refused these claims.",
            DiscordNotifier.Orange,
            fields: [.. failures.Take(MaxFields).Select(failure => (nameOf(failure.Key), ReasonText(failure.Key, failure.Value)))]);
        return embed with { InlineFields = false };
    }

    /// <summary>A game Steam just made free: its name, the offer and its header art.</summary>
    public static DiscordNotifier.Embed NewFreeGame(FreeGame game)
    {
        string offer = game.PermanentlyFree ? "Now **free-to-play** on Steam." : "**Free to keep** for a limited time.";
        string dlc = game is { BaseAppId: { } baseAppId, BaseName: { } baseName }
            ? $" DLC for {StoreLink(baseAppId, baseName)}."
            : string.Empty;

        return new DiscordNotifier.Embed(
            game.Name,
            offer + dlc,
            DiscordNotifier.Pink,
            ImageUrl: HeaderUrlOf(game.AppId),
            Url: StoreUrlOf(game.AppId));
    }

    private static string ReasonText(uint appId, string reason) =>
        (reason.Length == 0 ? reason : char.ToUpperInvariant(reason[0]) + reason[1..])
            .Replace(StorePage, $"[{StorePage}]({StoreUrlOf(appId)})", StringComparison.Ordinal);

    /// <summary>One embed per fresh unlock (one line for a burst), plus a 100 % embed once the set is complete.</summary>
    public static List<DiscordNotifier.Embed> Unlocks(UnlockReport report, PlayerCard card, uint appId, string gameName)
    {
        string storeUrl = StoreUrlOf(appId);
        (string, string) game = ("Game", StoreLink(appId, gameName));
        (string, string) progress = ("Progress", $"**{report.Unlocked} / {report.Total}** achievements");

        List<DiscordNotifier.Embed> embeds = report.IsBurst
            ?
            [
                card.Embed(
                    $"{report.Fresh.Count} achievements unlocked",
                    string.Join(", ", report.Fresh.Take(MaxListedBurstNames).Select(achievement => achievement.Name)),
                    DiscordNotifier.Pink,
                    fields: [game, progress],
                    titleUrl: storeUrl),
            ]
            : report.Fresh
                .Select(achievement => card.Embed(
                    achievement.Name,
                    achievement.Description ?? string.Empty,
                    DiscordNotifier.Pink,
                    fields: [game, ("Rarity", Rarity(achievement)), progress],
                    titleUrl: storeUrl,
                    thumbnailUrl: AchievementIconUrl(appId, achievement)))
                .ToList();

        if (report.IsComplete)
        {
            embeds.Add(card.Embed(
                $"All achievements · {gameName}",
                "Every achievement of the game is unlocked.",
                DiscordNotifier.Green,
                HeaderUrlOf(appId),
                titleUrl: storeUrl));
        }

        return embeds;
    }

    private static string Rarity(AchievementInfo achievement) =>
        achievement.GlobalPercent is { } percent ? $"{percent:0.#} % of players" : "—";

    /// <summary>Where a lowercase letter or digit meets the next capital.</summary>
    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex WordStart();
}
