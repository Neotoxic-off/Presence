using Presence.Steam;
using Presence.Steam.Progress;
using Xunit;

namespace Presence.Tests;

public sealed class BadgePageProgressTests
{
    internal static string Row(uint appId, string title, string progress) =>
        $"<div class=\"badge_row is_link\"><a class=\"badge_row_overlay\" href=\"https://steamcommunity.com/profiles/1/gamecards/{appId}/\"></a>"
        + $"<div class=\"badge_row_inner\"><div class=\"badge_title\">{title}&nbsp;<span>View details</span></div>{progress}</div></div>";

    internal static string Collected(int collected, int total) =>
        $"<div class=\"badge_progress_info\">\n\t{collected} of {total} cards collected</div>";

    [Theory]
    [InlineData("<div class=\"profile_xp_block_xp\">XP 1,234</div>", 1234L)]
    [InlineData("<div class=\"profile_xp_block_xp\">567 XP</div>", 567L)]
    [InlineData("<div class=\"profile_xp_block_xp\"></div>", null)]
    [InlineData("<div class=\"profile_xp_block_mid\">XP 50</div>", null)]
    [InlineData("<div class=\"profile_xp_block_xp\">XP 1,234 (66 to level 13)</div>", null)]
    [InlineData("<div class=\"profile_xp_block_xp\">Experience points</div>", null)]
    public void ParseXp_ReadsTheXpBlock(string html, long? expected)
    {
        Assert.Equal(expected, BadgePage.ParseXp(html));
    }

    [Fact]
    public void ParseCardSets_ReadsPartialAndReadySets_SkipsEmptyAndCommunityRows()
    {
        string html = Row(440, "Team Fortress 2", Collected(3, 8))
            + Row(570, "Dota &amp; Friends", "<a class=\"badge_craft_button\">Ready</a>")
            + Row(730, "Counter-Strike 2", string.Empty)
            + "<div class=\"badge_row is_link\"><a href=\"https://steamcommunity.com/profiles/1/badges/2/\"></a>"
            + "<div class=\"badge_row_inner\"><div class=\"badge_title\">Pillar of Community</div></div></div>";

        IReadOnlyList<CardSet>? sets = BadgePage.ParseCardSets(html);

        Assert.Equal(
            [new CardSet(440, "Team Fortress 2", 3, 8, false), new CardSet(570, "Dota & Friends", null, null, true)],
            sets);
    }

    [Theory]
    [InlineData("<div class=\"badge_count_info\">\n\t3 of 8 cards collected</div>")]
    [InlineData("<div class=\"badge_progress_info\">9 of 8 cards collected</div>")]
    [InlineData("<div class=\"badge_progress_info\">3 of 0 cards collected</div>")]
    [InlineData("<div class=\"badge_progress_info\">Cards: 3/8</div>")]
    public void ParseCardSets_CountMarkerUnreadable_KeepsTheSetWithUnknownCounts(string progress)
    {
        CardSet set = Assert.Single(BadgePage.ParseCardSets(Row(440, "TF2", progress)) ?? []);

        Assert.Equal((null, null, false), (set.Collected, set.Total, set.Ready));
    }

    [Fact]
    public void ParseCardSets_GameCardsWithoutRowMarker_IsUnknown()
    {
        string html = Row(440, "TF2", Collected(3, 8)).Replace("badge_row", "badge_line", StringComparison.Ordinal);

        Assert.Null(BadgePage.ParseCardSets(html));
    }

    [Fact]
    public void ParseCardSets_PageWithoutBadges_IsEmpty()
    {
        Assert.Equal([], BadgePage.ParseCardSets("<div class=\"badges_sheet\"></div>"));
    }

    [Fact]
    public void AddCardSets_AnyUnknownPage_MakesTheWholeListUnknown()
    {
        List<CardSet>? first = BadgePage.AddCardSets([], Row(440, "TF2", Collected(3, 8)));

        Assert.Single(first ?? []);
        Assert.Null(BadgePage.AddCardSets(first, "<a href=\"/gamecards/570/\"></a>"));
        Assert.Null(BadgePage.AddCardSets(null, Row(570, "Dota", Collected(1, 8))));
    }

    [Fact]
    public void ParseCardSets_RowWithoutTitle_NamesTheApp()
    {
        string html = "<div class=\"badge_row\"><a href=\"/gamecards/10/\"></a>" + Collected(1, 5) + "</div>";

        Assert.Equal("App 10", Assert.Single(BadgePage.ParseCardSets(html) ?? []).Name);
    }

    [Theory]
    [InlineData(0, 0L)]
    [InlineData(1, 100L)]
    [InlineData(10, 1000L)]
    [InlineData(11, 1200L)]
    [InlineData(20, 3000L)]
    [InlineData(25, 4500L)]
    public void XpForLevel_FollowsSteamsCurve(int level, long expected)
    {
        Assert.Equal(expected, SteamLevel.XpForLevel(level));
    }

    [Fact]
    public void XpForLevel_NegativeLevel_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SteamLevel.XpForLevel(-1));
    }

    [Theory]
    [InlineData(10, 1100L, 100L)]
    [InlineData(10, 1300L, 0L)]
    [InlineData(10, null, null)]
    public void XpToNextLevel_IsWhatTheNextLevelStillNeeds(int level, long? xp, long? expected)
    {
        Assert.Equal(expected, SteamLevel.XpToNextLevel(level, xp));
    }
}
