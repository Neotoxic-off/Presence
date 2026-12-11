using System.Text.RegularExpressions;

namespace Presence.Steam;

/// <summary>A game of the badges page and the trading cards it can still drop.</summary>
public sealed record CardDropGame(uint AppId, int DropsRemaining);

/// <summary>
/// Reads the account's own badges page
/// (<c>steamcommunity.com/profiles/{steamid64}/badges/?l=english&amp;p=N</c>), the
/// markup ArchiSteamFarm reads too: one <c>badge_row_inner</c> per badge, a
/// <c>card_drop_info_gamebadge_{appid}_…</c> dialog when the game drops cards,
/// and the count in <c>progress_info_bold</c> ("3 card drops remaining").
/// </summary>
public static partial class BadgePage
{
    /// <summary>Steam announces at most this many games at once.</summary>
    public const int MaxFarmedApps = 32;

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

            games.Add(new CardDropGame(appId, remaining));
        }

        return games;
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

    /// <summary>Games worth announcing, in page order, up to <paramref name="maxApps"/>.</summary>
    public static IReadOnlyList<uint> SelectFarmApps(IEnumerable<CardDropGame> games, int maxApps) =>
        games
            .Where(game => game.DropsRemaining > 0)
            .Select(game => game.AppId)
            .Distinct()
            .Take(maxApps)
            .ToList();

    [GeneratedRegex(@"id=""card_drop_info_gamebadge_(\d+)_")]
    private static partial Regex DropDialogPattern();

    [GeneratedRegex(@"class=""progress_info_bold""[^>]*>([^<]*)<")]
    private static partial Regex ProgressPattern();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsPattern();

    [GeneratedRegex(@"class=""pagelink""[^>]*>\s*(\d+)\s*<")]
    private static partial Regex PageLinkPattern();
}
