using Presence.FreeGames;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// One feed element at a time: what makes it a giveaway, and which link and
/// picture it gets. Every value comes from Epic, so odd shapes must not throw.
/// </summary>
public sealed class EpicFreeGamesParserEdgeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private const string Running =
        """ "promotions":{"promotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-10T16:00:00.000Z","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":0}}]}]} """;

    [Theory]
    [InlineData("""{"title":"No id",PROMO}""")]
    [InlineData("""{"id":"x",PROMO}""")]
    [InlineData("""{"id":5,"title":"Numeric id",PROMO}""")]
    [InlineData("""{"id":"x","title":"No promotions"}""")]
    [InlineData("""{"id":"x","title":"Paid","promotions":{"promotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-10T16:00:00.000Z","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":50}}]}]}}""")]
    [InlineData("""{"id":"x","title":"Text percentage","promotions":{"promotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-10T16:00:00.000Z","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":"0"}}]}]}}""")]
    [InlineData("""{"id":"x","title":"Bad date","promotions":{"promotionalOffers":[{"promotionalOffers":[{"startDate":"soon","endDate":"2026-12-17T16:00:00.000Z","discountSetting":{"discountPercentage":0}}]}]}}""")]
    [InlineData("""{"id":"x","title":"No end","promotions":{"promotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-10T16:00:00.000Z","discountSetting":{"discountPercentage":0}}]}]}}""")]
    [InlineData("""{"id":"x","title":"Offers not a list","promotions":{"promotionalOffers":{}}}""")]
    [InlineData("""{"id":"x","title":"Promotions null","promotions":null}""")]
    public void Parse_AnElementThatIsNotAFreeGiveaway_IsSkipped(string element)
    {
        IReadOnlyList<StoreGiveaway> giveaways = EpicFreeGamesParser.Parse(Feed(element), Now);

        Assert.Empty(giveaways);
    }

    [Fact]
    public void Parse_AGiveawayEndingExactlyNow_IsSkipped()
    {
        IReadOnlyList<StoreGiveaway> giveaways = EpicFreeGamesParser.Parse(
            Feed("""{"id":"x","title":"T",PROMO}"""), new DateTimeOffset(2026, 12, 17, 16, 0, 0, TimeSpan.Zero));

        Assert.Empty(giveaways);
    }

    [Fact]
    public void Parse_AGiveawayStartingExactlyNow_IsRunning()
    {
        StoreGiveaway giveaway = Assert.Single(EpicFreeGamesParser.Parse(
            Feed("""{"id":"x","title":"T",PROMO}"""), new DateTimeOffset(2026, 12, 10, 16, 0, 0, TimeSpan.Zero)));

        Assert.False(giveaway.Upcoming);
    }

    [Theory]
    [InlineData("""{"id":"x","title":"T","offerMappings":[{"pageSlug":"from-offer"}],"catalogNs":{"mappings":[{"pageSlug":"from-catalog"}]},"productSlug":"from-product",PROMO}""", "from-offer")]
    [InlineData("""{"id":"x","title":"T","offerMappings":[],"catalogNs":{"mappings":[{"pageSlug":"from-catalog"}]},PROMO}""", "from-catalog")]
    [InlineData("""{"id":"x","title":"T","catalogNs":{"mappings":[{"pageType":"home"}]},"productSlug":"from-product",PROMO}""", "from-product")]
    [InlineData("""{"id":"x","title":"T","productSlug":"Upper/Case",PROMO}""", null)]
    [InlineData("""{"id":"x","title":"T","productSlug":"[]",PROMO}""", null)]
    [InlineData("""{"id":"x","title":"T","offerMappings":[{"pageSlug":"evil/../path"}],PROMO}""", null)]
    public void Parse_LinksThePlainestSlugOrTheFreeGamesPage(string element, string? expectedSlug)
    {
        StoreGiveaway giveaway = Assert.Single(EpicFreeGamesParser.Parse(Feed(element), Now));

        Assert.Equal(
            expectedSlug is null ? EpicFreeGamesParser.FreeGamesPage : "https://store.epicgames.com/en-US/p/" + expectedSlug,
            giveaway.Url);
    }

    [Theory]
    [InlineData("""[{"type":"Thumbnail","url":"https://cdn/thumb.jpg"},{"type":"OfferImageWide","url":"https://cdn/wide.jpg"}]""", "https://cdn/wide.jpg")]
    [InlineData("""[{"type":"Thumbnail","url":"https://cdn/thumb.jpg"}]""", "https://cdn/thumb.jpg")]
    [InlineData("""[{"type":"OfferImageWide","url":"http://cdn/insecure.jpg"}]""", null)]
    [InlineData("""[{"type":"OfferImageWide","url":"not a url"}]""", null)]
    [InlineData("""[{"type":"OfferImageWide"},{"type":"Thumbnail","url":"https://cdn/thumb.jpg"}]""", "https://cdn/thumb.jpg")]
    [InlineData("""[{"type":"DieselStoreFrontTall","url":"https://cdn/tall.jpg"}]""", null)]
    [InlineData("[]", null)]
    public void Parse_PicksAWideHttpsImageThenTheThumbnail(string keyImages, string? expected)
    {
        StoreGiveaway giveaway = Assert.Single(EpicFreeGamesParser.Parse(
            Feed($$"""{"id":"x","title":"T","keyImages":{{keyImages}},PROMO}"""), Now));

        Assert.Equal(expected, giveaway.ImageUrl);
    }

    private static string Feed(string element) =>
        ("""{"data":{"Catalog":{"searchStore":{"elements":["""
        + element
        + "]}}}}").Replace("PROMO", Running, StringComparison.Ordinal);
}
