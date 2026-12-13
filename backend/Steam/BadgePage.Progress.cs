using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Presence.Steam;

/// <summary>A game's trading card set on the badges page: cards held out of the set, or ready to craft.</summary>
/// <remarks>Collected and Total are null when the page shows cards but not a count Presence can read.</remarks>
internal sealed record CardSet(uint AppId, string Name, int? Collected, int? Total, bool Ready);

/// <summary>What the badges pages say about progress: the account's XP and its card sets, each null when unknown.</summary>
internal sealed record BadgeSnapshot(long? Xp, IReadOnlyList<CardSet>? CardSets, DateTimeOffset ReadAt);

/// <summary>
/// Progress read from the same badges pages the card farmer reads: the XP block
/// at the top of page 1 (<c>profile_xp_block_xp</c>, "XP 1,234") and, per game
/// row, <c>badge_progress_info</c> ("3 of 8 cards collected") or a
/// <c>badge_craft_button</c> when the set is complete.
/// </summary>
internal static partial class BadgePage
{
    private const string CardsCollectedText = "cards collected";

    /// <summary>The account's XP, null when the page has no XP block or its text is not "XP 1,234" / "1,234 XP".</summary>
    public static long? ParseXp(string html)
    {
        Match block = XpPattern().Match(html);

        if (!block.Success)
        {
            return null;
        }

        Match number = XpTextPattern().Match(block.Groups[1].Value.Trim());
        return number.Success
            && long.TryParse(number.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out long xp)
                ? xp
                : null;
    }

    /// <summary>
    /// Adds a page's card sets to those read so far; null (unknown) once any page
    /// is unknown, so a page Steam changed never shows as "no card sets".
    /// </summary>
    public static List<CardSet>? AddCardSets(List<CardSet>? sets, string html) =>
        sets is not null && ParseCardSets(html) is { } found ? [.. sets, .. found] : null;

    /// <summary>
    /// Game rows holding at least one card or ready to craft; other badges are
    /// skipped. Null when the page links game cards but has no badge row marker.
    /// </summary>
    public static IReadOnlyList<CardSet>? ParseCardSets(string html)
    {
        if (!RowStartPattern().IsMatch(html))
        {
            return GameCardsLinkPattern().IsMatch(html) ? null : [];
        }

        List<CardSet> sets = [];

        foreach (string row in RowStartPattern().Split(html).Skip(1))
        {
            if (ParseCardSet(row) is { } set)
            {
                sets.Add(set);
            }
        }

        return sets;
    }

    private static CardSet? ParseCardSet(string row)
    {
        Match game = GameCardsLinkPattern().Match(row);

        if (!game.Success || !uint.TryParse(game.Groups[1].Value, out uint appId) || appId == 0)
        {
            return null;
        }

        bool ready = row.Contains("badge_craft_button", StringComparison.Ordinal);
        (int Collected, int Total)? counts = ParseCounts(row);
        // An unreadable count still holds cards when the row has the progress marker or says "cards collected".
        bool holdsCards = counts is { } known
            ? known.Collected > 0
            : row.Contains("badge_progress_info", StringComparison.Ordinal) || row.Contains(CardsCollectedText, StringComparison.Ordinal);

        if (!ready && !holdsCards)
        {
            return null;
        }

        Match title = TitlePattern().Match(row);
        string name = title.Success ? WebUtility.HtmlDecode(title.Groups[1].Value).Trim() : string.Empty;
        return new CardSet(appId, name.Length > 0 ? name : $"App {appId}", counts?.Collected, counts?.Total, ready);
    }

    /// <summary>"3 of 8 cards collected"; null when the marker is missing or the numbers make no sense.</summary>
    private static (int Collected, int Total)? ParseCounts(string row)
    {
        Match progress = CardProgressPattern().Match(row);

        if (!progress.Success)
        {
            return null;
        }

        int collected = int.Parse(progress.Groups[1].Value, CultureInfo.InvariantCulture);
        int total = int.Parse(progress.Groups[2].Value, CultureInfo.InvariantCulture);
        return total > 0 && collected <= total ? (collected, total) : null;
    }

    [GeneratedRegex(@"class=""profile_xp_block_xp""[^>]*>([^<]*)<")]
    private static partial Regex XpPattern();

    [GeneratedRegex(@"^(?:XP\s*)?(\d{1,3}(?:,\d{3})*|\d+)(?:\s*XP)?$")]
    private static partial Regex XpTextPattern();

    [GeneratedRegex(@"class=""badge_row[\s""]")]
    private static partial Regex RowStartPattern();

    [GeneratedRegex(@"/gamecards/(\d+)/")]
    private static partial Regex GameCardsLinkPattern();

    [GeneratedRegex(@"class=""badge_progress_info""[^>]*>\s*(\d{1,4}) of (\d{1,4}) cards collected")]
    private static partial Regex CardProgressPattern();

    [GeneratedRegex(@"class=""badge_title""[^>]*>([^<]+)")]
    private static partial Regex TitlePattern();
}
