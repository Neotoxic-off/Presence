using System.Globalization;
using System.Text.RegularExpressions;

namespace Presence.Steam;

/// <summary>A game of the badges page, the trading cards it can still drop and its playtime.</summary>
public sealed record CardDropGame(uint AppId, int DropsRemaining, double HoursPlayed);

/// <summary>
/// Reads the account's own badges page
/// (<c>steamcommunity.com/profiles/{steamid64}/badges/?l=english&amp;p=N</c>), the
/// markup ArchiSteamFarm reads too: one <c>badge_row_inner</c> per badge, a
/// <c>card_drop_info_gamebadge_{appid}_…</c> dialog when the game drops cards,
/// the count in <c>progress_info_bold</c> ("3 card drops remaining") and the
/// playtime in <c>badge_title_stats_playtime</c> ("12.3 hrs on record").
/// </summary>
public static partial class BadgePage
{
    /// <summary>Steam announces at most this many games at once.</summary>
    public const int MaxFarmedApps = 32;

    /// <summary>
    /// ArchiSteamFarm's default HoursUntilCardDrops: a restricted account drops
    /// nothing from a game before this much playtime.
    /// </summary>
    public const double HoursUntilCardDrops = 3;

    /// <summary>shortcut: pages past this one are ignored, raise it if an account has over 1500 card games.</summary>
    public const int MaxPages = 10;

    private const string RowMarker = "class=\"badge_row_inner\"";

    public static string UrlFor(ulong steamId, int page) =>
        $"https://steamcommunity.com/profiles/{steamId}/badges/?l=english&p={page}";

    /// <summary>
    /// Games with a card-drop counter. "No card drops remaining" reads as 0;
    /// rows without the drop dialog (event or community badges) are skipped.
    /// </summary>
    public static IReadOnlyList<CardDropGame> ParseDrops(string html)
    {
        List<CardDropGame> games = [];

        foreach (string row in html.Split(RowMarker).Skip(1))
        {
            Match dialog = DropDialogPattern().Match(row);
            Match progress = ProgressPattern().Match(row);

            if (!dialog.Success
                || !progress.Success
                || !uint.TryParse(dialog.Groups[1].Value, out uint appId)
                || appId == 0)
            {
                continue;
            }

            Match count = DigitsPattern().Match(progress.Groups[1].Value);
            int remaining = count.Success && int.TryParse(count.Value, out int drops) ? drops : 0;

            games.Add(new CardDropGame(appId, remaining, ParseHours(row)));
        }

        return games;
    }

    /// <summary>"1,234.5 hrs on record"; Steam prints no playtime for an unplayed game, which reads as 0.</summary>
    private static double ParseHours(string row)
    {
        Match playtime = PlaytimePattern().Match(row);

        return playtime.Success
            && double.TryParse(playtime.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out double hours)
            ? hours
            : 0;
    }

    /// <summary>Number of pages the badge list spans, from the pager links, capped at <see cref="MaxPages"/>.</summary>
    public static int ParsePageCount(string html)
    {
        int pages = 1;

        foreach (Match link in PageLinkPattern().Matches(html))
        {
            if (int.TryParse(link.Groups[1].Value, out int page))
            {
                pages = Math.Max(pages, page);
            }
        }

        return Math.Min(pages, MaxPages);
    }

    /// <summary>
    /// True when the page was rendered for this account. The public version of
    /// the page carries no drop counters, so reading it signed out would look
    /// like "nothing left to farm".
    /// </summary>
    public static bool IsSignedInAs(string html, ulong steamId) =>
        html.Contains($"g_steamID = \"{steamId}\"", StringComparison.Ordinal);

    /// <summary>
    /// ArchiSteamFarm's default (Complex) pick. The first game in page order past
    /// <see cref="HoursUntilCardDrops"/> is idled alone, since several games at
    /// once drop almost nothing. When none is past it, up to
    /// <paramref name="maxApps"/> games idle together, most played first, to reach it.
    /// </summary>
    public static IReadOnlyList<uint> SelectFarmApps(IEnumerable<CardDropGame> games, int maxApps)
    {
        List<CardDropGame> withDrops = games
            .Where(game => game.DropsRemaining > 0)
            .DistinctBy(game => game.AppId)
            .ToList();

        if (withDrops.Find(game => game.HoursPlayed >= HoursUntilCardDrops) is { } ready)
        {
            return [ready.AppId];
        }

        return withDrops
            .OrderByDescending(game => game.HoursPlayed)
            .Take(maxApps)
            .Select(game => game.AppId)
            .ToList();
    }

    [GeneratedRegex(@"id=""card_drop_info_gamebadge_(\d+)_")]
    private static partial Regex DropDialogPattern();

    [GeneratedRegex(@"class=""progress_info_bold""[^>]*>([^<]*)<")]
    private static partial Regex ProgressPattern();

    [GeneratedRegex(@"class=""badge_title_stats_playtime""[^>]*>[^<]*?([\d.,]+)\s*hrs? on record")]
    private static partial Regex PlaytimePattern();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsPattern();

    [GeneratedRegex(@"class=""pagelink""[^>]*>\s*(\d+)\s*<")]
    private static partial Regex PageLinkPattern();
}
