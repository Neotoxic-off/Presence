using System.Text.Json;
using Presence.FreeGames;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Fixtures are trimmed copies of the live <c>freeGamesPromotions</c> feed
/// (Dec 2026). A parsing slip means a missed giveaway or a paid game announced as free.
/// </summary>
public sealed class EpicFreeGamesParserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> FeedsWithoutGiveaways =>
        new() { Fixtures.Read("epic-empty.json"), "{}", "[]", """{"data":{"Catalog":null}}""" };

    [Fact]
    public void Reads_the_running_giveaway_and_skips_paid_discounts()
    {
        DateTimeOffset start = new(2026, 12, 10, 16, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = new(2026, 12, 17, 16, 0, 0, TimeSpan.Zero);

        StoreGiveaway giveaway =
            Assert.Single(EpicFreeGamesParser.Parse(Fixtures.Read("epic-current.json"), Now));

        Assert.Equal(
            new StoreGiveaway(
                $"epic:641526672f1141f68b0c0d2ae293e523:{start.ToUnixTimeSeconds()}",
                "Epic Games Store",
                "Skull and Bones Deluxe Edition",
                "https://store.epicgames.com/en-US/p/skull-and-bones--deluxe-edition",
                "https://cdn1.epicgames.com/offer/0c05e0889c3e42a4be1d81077d6e653a/EGST_Edition_Thumbnail_1920X1080_1920x1080-2d37d0c820514baa97ee137291b9b4c9",
                start,
                end,
                Upcoming: false),
            giveaway);
    }

    [Fact]
    public void Lists_upcoming_giveaways_with_a_store_link()
    {
        IReadOnlyList<StoreGiveaway> giveaways =
            EpicFreeGamesParser.Parse(Fixtures.Read("epic-upcoming.json"), Now);

        Assert.Equal(
            new[]
            {
                ("Mystery Game 2 - Holiday Sale 2026", EpicFreeGamesParser.FreeGamesPage, true),
                ("Them's Fightin' Herds", "https://store.epicgames.com/en-US/p/thems-fightin-herds", true),
            },
            giveaways.Select(giveaway => (giveaway.Title, giveaway.Url, giveaway.Upcoming)));
    }

    [Fact]
    public void Drops_a_giveaway_once_it_has_ended()
    {
        DateTimeOffset end = new(2026, 12, 17, 16, 0, 0, TimeSpan.Zero);

        Assert.Empty(EpicFreeGamesParser.Parse(Fixtures.Read("epic-current.json"), end));
    }

    [Theory]
    [MemberData(nameof(FeedsWithoutGiveaways))]
    public void Yields_nothing_for_an_empty_or_unexpected_feed(string feed)
    {
        Assert.Empty(EpicFreeGamesParser.Parse(feed, Now));
    }

    [Fact]
    public void Throws_on_a_truncated_feed()
    {
        Assert.ThrowsAny<JsonException>(
            () => EpicFreeGamesParser.Parse(Fixtures.Read("epic-malformed.json"), Now));
    }
}

internal static class Fixtures
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
}
