using System.Text.Json;
using Presence.Api;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Free-to-keep promotions are refused by the client session; Steam only grants
/// them through the store's free package. Without that package id the claim
/// had nothing to fall back on and every giveaway ended as "store only".
/// </summary>
public sealed class FreeGamesClaimTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static FreeGame? Parse(uint appId, string json)
    {
        using var document = JsonDocument.Parse(json);
        return FreeGamesWatcher.ParseAppDetails(appId, document.RootElement, Now);
    }

    [Fact]
    public void A_full_discount_promotion_carries_its_free_package()
    {
        FreeGame? game = Parse(
            123,
            """
            {"123":{"success":true,"data":{"type":"game","name":"Giveaway","is_free":false,
              "price_overview":{"discount_percent":100,"final":0},
              "package_groups":[{"name":"default","subs":[
                {"packageid":5000,"price_in_cents_with_discount":1999},
                {"packageid":5001,"price_in_cents_with_discount":0}]}]}}}
            """);

        Assert.Equal(new FreeGame(123, "Giveaway", false, Now.ToString("O"), 5001), game);
    }

    [Fact]
    public void A_free_to_play_title_without_packages_has_no_package()
    {
        FreeGame? game = Parse(
            440,
            """{"440":{"success":true,"data":{"type":"game","name":"Team Fortress 2","is_free":true}}}""");

        Assert.Equal(new FreeGame(440, "Team Fortress 2", true, Now.ToString("O")), game);
    }

    [Fact]
    public void A_full_discount_dlc_is_free_to_keep_even_when_steam_flags_it_free()
    {
        // Trimmed from the live appdetails of Dying Light - Hellraid (Dec 2026).
        FreeGame? game = Parse(
            1300710,
            """
            {"1300710":{"success":true,"data":{"type":"dlc","name":"Dying Light - Hellraid","is_free":true,
              "price_overview":{"initial":999,"final":299,"discount_percent":100},
              "package_groups":[{"subs":[
                {"packageid":1963242,"price_in_cents_with_discount":0},
                {"packageid":453706,"price_in_cents_with_discount":299}]}]}}}
            """);

        Assert.Equal(new FreeGame(1300710, "Dying Light - Hellraid", false, Now.ToString("O"), 1963242), game);
    }

    [Theory]
    [InlineData("""{"appid":"239140","name":"Dying Light"}""", 239140u, "Dying Light")]
    [InlineData("""{"appid":239140,"name":"Dying Light"}""", 239140u, "Dying Light")]
    [InlineData("""{"appid":"239140"}""", 239140u, null)]
    [InlineData("""{"appid":"not a number","name":"Dying Light"}""", null, null)]
    [InlineData("""{"appid":"0","name":"Dying Light"}""", null, null)]
    [InlineData("""{"name":"Dying Light"}""", null, null)]
    [InlineData("""[]""", null, null)]
    public void ParseAppDetails_DlcFullGame_IsKeptAsTheBaseGame(string fullGame, uint? baseAppId, string? baseName)
    {
        FreeGame? game = Parse(
            1300710,
            $$$$"""
            {"1300710":{"success":true,"data":{"type":"dlc","name":"Dying Light - Hellraid","is_free":true,
              "fullgame":{{{{fullGame}}}},
              "price_overview":{"discount_percent":100},
              "package_groups":[{"subs":[{"packageid":1963242,"price_in_cents_with_discount":0}]}]}}}
            """);

        Assert.Equal((baseAppId, baseName), (game?.BaseAppId, game?.BaseName));
    }

    [Fact]
    public void ParseAppDetails_WithoutFullGame_HasNoBaseGame()
    {
        FreeGame? game = Parse(
            440,
            """{"440":{"success":true,"data":{"type":"game","name":"Team Fortress 2","is_free":true}}}""");

        Assert.Equal((null, null), (game?.BaseAppId, game?.BaseName));
    }

    [Theory]
    [InlineData("""{"9":{"success":true,"data":{"type":"game","name":"Paid","price_overview":{"discount_percent":50}}}}""")]
    [InlineData("""{"9":{"success":true,"data":{"type":"music","name":"Free Soundtrack","is_free":true}}}""")]
    [InlineData("""{"9":{"success":false}}""")]
    [InlineData("""{"9":{"success":true,"data":[]}}""")]
    [InlineData("""{"9":{"success":true,"data":{"type":"game","is_free":"yes","price_overview":{"discount_percent":"100"}}}}""")]
    [InlineData("""[]""")]
    public void Anything_not_free_or_malformed_is_not_a_free_game(string json)
    {
        Assert.Null(Parse(9, json));
    }

    [Fact]
    public void A_cache_written_before_package_ids_still_loads()
    {
        List<FreeGame>? games = JsonSerializer.Deserialize<List<FreeGame>>(
            """[{"appId":123,"name":"Old","permanentlyFree":false,"firstSeen":"2026-01-01T00:00:00Z"}]""",
            JsonSerializerOptions.Web);

        Assert.Equal([new FreeGame(123, "Old", false, "2026-01-01T00:00:00Z")], games);
    }

    [Fact]
    public void A_cache_written_before_base_games_still_loads()
    {
        List<FreeGame>? games = JsonSerializer.Deserialize<List<FreeGame>>(
            """[{"appId":123,"name":"Old DLC","permanentlyFree":false,"firstSeen":"2026-01-01T00:00:00Z","packageId":501}]""",
            JsonSerializerOptions.Web);

        Assert.Equal([new FreeGame(123, "Old DLC", false, "2026-01-01T00:00:00Z", 501)], games);
    }

    [Fact]
    public void A_cached_dlc_keeps_its_base_game()
    {
        FreeGame dlc = new(123, "DLC", false, "x", 501, 100, "Base");

        FreeGame? loaded = JsonSerializer.Deserialize<FreeGame>(
            JsonSerializer.Serialize(dlc, JsonSerializerOptions.Web), JsonSerializerOptions.Web);

        Assert.Equal(dlc, loaded);
    }

    [Fact]
    public void Only_games_with_a_free_package_are_handed_to_the_store_claim()
    {
        FreeGame[] games = [Promo(1, 501), Promo(2, null), new FreeGame(3, "F2P", true, "x")];

        Assert.Equal(new Dictionary<uint, uint> { [1] = 501 }, FreeGamesEndpoints.FreePackages(games));
    }

    [Fact]
    public void A_promotion_granted_through_the_store_counts_as_added()
    {
        FreeGame[] games = [Promo(1, 501)];

        FreeLicenseResult summary = FreeGamesEndpoints.Summarize(
            "alice", games, [1], new FreeLicenseResult(true, [1], "Added 1 game(s)", Ungranted: []));

        Assert.Equal("added 1 game(s) to alice", summary.Message);
        Assert.Equal([], summary.StoreOnly);
    }

    [Fact]
    public void A_refused_store_claim_reports_the_reason_steam_gave()
    {
        FreeGame[] games = [Promo(1, 501), Promo(2, null), new FreeGame(3, "F2P", true, "x")];
        FreeLicenseResult result = new(
            false,
            [],
            "Nothing added",
            Ungranted: [1, 2, 3],
            Reasons: new Dictionary<uint, string> { [1] = "the store refused it", [3] = VerifiedLicenseClaimer.NotInLibraryReason });

        FreeLicenseResult summary = FreeGamesEndpoints.Summarize("alice", games, [1, 2, 3], result);

        Assert.Equal(
            "Nothing added — Game 2 — free-to-keep promotion with no free package listed, take it from the store page; "
            + "Game 1 — the store refused it; F2P — Steam said granted but it is not in the library",
            summary.Message);
        Assert.Equal([2u], summary.StoreOnly);
    }

    private static FreeGame Promo(uint appId, uint? packageId) =>
        new(appId, $"Game {appId}", false, "x", packageId);
}
