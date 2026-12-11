using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The badges page decides which games card farming announces; a parsing slip
/// either idles games that drop nothing or ends farming with drops left.
/// </summary>
public sealed class BadgePageTests
{
    private const ulong SteamId = 76561198000000001;

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Reads_the_remaining_drops_of_every_card_game()
    {
        IReadOnlyList<CardDropGame> games = BadgePage.ParseDrops(Fixture("badges-several.html"));

        Assert.Equal(
            [new CardDropGame(440, 3, 12.3), new CardDropGame(570, 0, 140), new CardDropGame(730, 1, 0.4)],
            games);
    }

    [Fact]
    public void A_page_with_no_drops_left_selects_nothing()
    {
        IReadOnlyList<CardDropGame> games = BadgePage.ParseDrops(Fixture("badges-none.html"));

        Assert.Equal([new CardDropGame(570, 0, 0)], games);
        Assert.Empty(BadgePage.SelectFarmApps(games, BadgePage.MaxFarmedApps));
    }

    [Fact]
    public void Malformed_rows_are_skipped()
    {
        Assert.Empty(BadgePage.ParseDrops(Fixture("badges-malformed.html")));
    }

    [Theory]
    [InlineData("badges-several.html", 3)]
    [InlineData("badges-none.html", 1)]
    [InlineData("badges-malformed.html", 1)]
    public void Page_count_comes_from_the_pager(string fixture, int expected)
    {
        Assert.Equal(expected, BadgePage.ParsePageCount(Fixture(fixture)));
    }

    [Fact]
    public void Page_count_is_capped()
    {
        string html = """<a class="pagelink" href="?p=99">99</a>""";

        Assert.Equal(BadgePage.MaxPages, BadgePage.ParsePageCount(html));
    }

    [Theory]
    [InlineData("g_steamID = \"76561198000000001\";", true)]
    [InlineData("g_steamID = \"76561198000000002\";", false)]
    [InlineData("g_steamID = false;", false)]
    public void Only_a_page_rendered_for_the_account_counts(string script, bool expected)
    {
        Assert.Equal(expected, BadgePage.IsSignedInAs($"<script>{script}</script>", SteamId));
    }

    [Theory]
    [InlineData("&nbsp;12.3 hrs on record", 12.3)]
    [InlineData("&nbsp;1,234.5 hrs on record", 1234.5)]
    [InlineData("&#160;1 hr on record", 1)]
    [InlineData("&nbsp;", 0)]
    public void Playtime_is_read_from_the_badge_row(string playtime, double expected)
    {
        string html = $"""
            <div class="badge_row_inner"><div class="badge_title_stats_playtime">{playtime}</div>
            <span class="progress_info_bold">2 card drops remaining</span>
            <div id="card_drop_info_gamebadge_440_1_0"></div></div>
            """;

        Assert.Equal(expected, Assert.Single(BadgePage.ParseDrops(html)).HoursPlayed);
    }

    [Fact]
    public void Selection_farms_the_first_game_past_the_hours_threshold_alone_in_page_order()
    {
        // ArchiSteamFarm's default FarmingOrders is empty (Unordered): page order, not most drops.
        CardDropGame[] games =
        [
            new(10, 0, 50), new(20, 1, 0.5), new(440, 1, BadgePage.HoursUntilCardDrops), new(730, 9, 12),
        ];

        Assert.Equal([440u], BadgePage.SelectFarmApps(games, BadgePage.MaxFarmedApps));
    }

    [Fact]
    public void Selection_under_the_hours_threshold_idles_games_together_most_played_first_without_duplicates()
    {
        CardDropGame[] games =
        [
            new(440, 3, 0.4), new(570, 0, 2.9), new(730, 1, 2.5), new(440, 3, 0.4), new(10, -1, 2.9), new(20, 1, 0),
        ];

        Assert.Equal([730u, 440u, 20u], BadgePage.SelectFarmApps(games, BadgePage.MaxFarmedApps));
    }

    [Fact]
    public void Selection_stops_at_the_steam_limit()
    {
        IEnumerable<CardDropGame> games = Enumerable.Range(1, 40).Select(id => new CardDropGame((uint)id, 1, 0));

        IReadOnlyList<uint> selected = BadgePage.SelectFarmApps(games, BadgePage.MaxFarmedApps);

        Assert.Equal(BadgePage.MaxFarmedApps, selected.Count);
        Assert.Equal(1u, selected[0]);
        Assert.Equal(32u, selected[^1]);
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("")]
    public void ParseDrops_UnreadablePlaytime_ReadsAsZeroHours(string hours)
    {
        string html = "<div class=\"badge_row_inner\">"
            + $"<div class=\"badge_title_stats_playtime\">&nbsp;{hours} hrs on record</div>"
            + "<span class=\"progress_info_bold\">2 card drops remaining</span>"
            + "<div id=\"card_drop_info_gamebadge_440_1_0\"></div></div>";

        Assert.Equal(new CardDropGame(440, 2, 0), Assert.Single(BadgePage.ParseDrops(html)));
    }

    [Theory]
    [InlineData(null, "https://avatars.akamai.steamstatic.com/fef49e7fa7e1997310d705b2a6158ff8dc1cdfeb_full.jpg")]
    [InlineData("abc123", "https://avatars.akamai.steamstatic.com/abc123_full.jpg")]
    public void SteamAvatars_UrlFor_FallsBackToTheDefaultAvatar(string? hash, string expected)
    {
        Assert.Equal(expected, SteamAvatars.UrlFor(hash));
    }
}
