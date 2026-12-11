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
            [new CardDropGame(440, 3), new CardDropGame(570, 0), new CardDropGame(730, 1)],
            games);
    }

    [Fact]
    public void A_page_with_no_drops_left_selects_nothing()
    {
        IReadOnlyList<CardDropGame> games = BadgePage.ParseDrops(Fixture("badges-none.html"));

        Assert.Equal([new CardDropGame(570, 0)], games);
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

    [Fact]
    public void Selection_keeps_games_with_drops_in_page_order_without_duplicates()
    {
        CardDropGame[] games =
        [
            new(440, 3), new(570, 0), new(730, 1), new(440, 3), new(10, -1),
        ];

        Assert.Equal([440u, 730u], BadgePage.SelectFarmApps(games, BadgePage.MaxFarmedApps));
    }

    [Fact]
    public void Selection_stops_at_the_steam_limit()
    {
        IEnumerable<CardDropGame> games = Enumerable.Range(1, 40).Select(id => new CardDropGame((uint)id, 1));

        IReadOnlyList<uint> selected = BadgePage.SelectFarmApps(games, BadgePage.MaxFarmedApps);

        Assert.Equal(BadgePage.MaxFarmedApps, selected.Count);
        Assert.Equal(1u, selected[0]);
        Assert.Equal(32u, selected[^1]);
    }
}
