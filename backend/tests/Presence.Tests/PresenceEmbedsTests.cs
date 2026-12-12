using Presence.Notifications;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>The Discord cards of a player: Steam-profile look, readable numbers, no flood on a burst.</summary>
public sealed class PresenceEmbedsTests
{
    private const string DefaultAvatar =
        "https://avatars.akamai.steamstatic.com/fef49e7fa7e1997310d705b2a6158ff8dc1cdfeb_full.jpg";

    private static readonly PlayerCard Card = new("Alice", null, 76561198000000000);

    private static AchievementInfo Achievement(string name, double? percent = null, string? icon = null) =>
        new(name, name, $"{name} done", icon, null, Hidden: false, Unlocked: true, null, percent);

    [Theory]
    [InlineData(0, "0 min")]
    [InlineData(59, "59 min")]
    [InlineData(60, "1 h")]
    [InlineData(90, "1.5 h")]
    public void FormatMinutes_UsesMinutesUnderAnHour(long minutes, string expected) =>
        Assert.Equal(expected, PresenceEmbeds.FormatMinutes(minutes));

    [Theory]
    [InlineData(-5, "▱▱▱▱▱")]
    [InlineData(0, "▱▱▱▱▱")]
    [InlineData(40, "▰▰▱▱▱")]
    [InlineData(100, "▰▰▰▰▰")]
    [InlineData(150, "▰▰▰▰▰")]
    public void ProgressBar_FillsOneCellPerFifthClamped(double percent, string expected) =>
        Assert.Equal(expected, PresenceEmbeds.ProgressBar(percent));

    [Fact]
    public void StatsFields_WithAGoal_ShowsProgress()
    {
        List<(string Name, string Value)> fields = PresenceEmbeds.StatsFields(new PlaytimeSummary(90, 120, 3));

        Assert.Equal([("Emulated", "**1.5 h**"), ("On Steam", "**2 h**"), ("Goal", "▰▰▱▱▱ 50 % of 3 h")], fields);
    }

    [Fact]
    public void StatsFields_WithoutGoalOrSteamTime_ShowsADash()
    {
        List<(string Name, string Value)> fields = PresenceEmbeds.StatsFields(new PlaytimeSummary(5, null, 0));

        Assert.Equal([("Emulated", "**5 min**"), ("On Steam", "—")], fields);
    }

    [Fact]
    public void StatsFields_PastTheGoal_CapsAtAHundredPercent()
    {
        List<(string Name, string Value)> fields = PresenceEmbeds.StatsFields(new PlaytimeSummary(600, null, 1));

        Assert.Equal(("Goal", "▰▰▰▰▰ 100 % of 1 h"), fields[^1]);
    }

    [Theory]
    [InlineData("InvalidPassword", "Invalid password")]
    [InlineData("InGame", "In game")]
    [InlineData("Stopped", "Stopped")]
    [InlineData("", "")]
    public void Humanize_SplitsPascalCaseIntoASentence(string name, string expected) =>
        Assert.Equal(expected, PresenceEmbeds.Humanize(name));

    [Theory]
    [InlineData(new[] { "A" }, "A")]
    [InlineData(new[] { "A", "B" }, "A and B")]
    [InlineData(new[] { "A", "B", "C" }, "A, B and C")]
    public void JoinNames_ReadsLikeASentence(string[] names, string expected) =>
        Assert.Equal(expected, PresenceEmbeds.JoinNames(names));

    [Fact]
    public void LicensesAdded_NamesTheGamesWithLinksAndShowsTheFirstHeader()
    {
        DiscordNotifier.Embed embed = PresenceEmbeds.LicensesAdded(Card, [440, 620], appId => $"G{appId}");

        Assert.Equal(
            ("2 free games added", "[G440](https://store.steampowered.com/app/440) and [G620](https://store.steampowered.com/app/620) are now in the library.", DiscordNotifier.Green),
            (embed.Title, embed.Description, embed.Color));
        Assert.Equal("https://cdn.akamai.steamstatic.com/steam/apps/440/header.jpg", embed.ImageUrl);
        Assert.Equal("https://store.steampowered.com/app/440", embed.Url);
    }

    [Fact]
    public void LicensesAdded_OneGame_UsesTheSingular()
    {
        DiscordNotifier.Embed embed = PresenceEmbeds.LicensesAdded(Card, [440], appId => "TF2");

        Assert.Equal(
            ("Free game added", "[TF2](https://store.steampowered.com/app/440) is now in the library."),
            (embed.Title, embed.Description));
    }

    [Fact]
    public void LicensesNotAdded_GivesEachGameAFullWidthFieldLinkingTheStorePage()
    {
        Dictionary<uint, string> failures = new()
        {
            [620] = "not free on demand — claim it from the store page",
            [413150] = "rate limited by Steam, retry in a minute",
        };

        DiscordNotifier.Embed embed = PresenceEmbeds.LicensesNotAdded(Card, failures, appId => $"G{appId}");

        Assert.Equal(("2 free games not added", DiscordNotifier.Orange, false), (embed.Title, embed.Color, embed.InlineFields));
        Assert.Equal(
            [
                ("G620", "Not free on demand — claim it from the [store page](https://store.steampowered.com/app/620)"),
                ("G413150", "Rate limited by Steam, retry in a minute"),
            ],
            embed.Fields);
    }

    [Theory]
    [InlineData(true, null, "Now **free-to-play** on Steam.")]
    [InlineData(false, null, "**Free to keep** for a limited time.")]
    [InlineData(false, "Portal", "**Free to keep** for a limited time. DLC for [Portal](https://store.steampowered.com/app/400).")]
    public void NewFreeGame_IsAStoreCardNamedAfterTheGame(bool permanentlyFree, string? baseName, string expected)
    {
        FreeGame game = new(620, "Portal 2", permanentlyFree, "2026-12-01", BaseAppId: baseName is null ? null : 400, BaseName: baseName);

        DiscordNotifier.Embed embed = PresenceEmbeds.NewFreeGame(game);

        Assert.Equal(
            ("Portal 2", expected, "https://store.steampowered.com/app/620", "https://cdn.akamai.steamstatic.com/steam/apps/620/header.jpg"),
            (embed.Title, embed.Description, embed.Url, embed.ImageUrl));
        Assert.Null(embed.AuthorName);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("abc.jpg", "https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/440/abc.jpg")]
    public void AchievementIconUrl_PointsAtTheCdnWhenTheIconIsKnown(string? icon, string? expected) =>
        Assert.Equal(expected, PresenceEmbeds.AchievementIconUrl(440, Achievement("A", icon: icon)));

    [Fact]
    public void Embed_OfAKnownPlayer_LinksTheProfileWithTheDefaultAvatarUntilKnownAndNoThumbnail()
    {
        DiscordNotifier.Embed embed = Card.Embed("T", "D", DiscordNotifier.Green, titleUrl: "https://store/440");

        Assert.Equal(
            ("Alice", DefaultAvatar, null, "https://steamcommunity.com/profiles/76561198000000000", "https://store/440"),
            (embed.AuthorName, embed.AuthorAvatarUrl, embed.ThumbnailUrl, embed.AuthorUrl, embed.Url));
    }

    [Fact]
    public void Embed_BeforeTheSteamIdIsKnown_HasNoProfileLink()
    {
        DiscordNotifier.Embed embed = new PlayerCard("alice", "abc", null).Embed("T", "D", DiscordNotifier.Green);

        Assert.Null(embed.AuthorUrl);
        Assert.Equal("https://avatars.akamai.steamstatic.com/abc_full.jpg", embed.AuthorAvatarUrl);
    }

    [Fact]
    public void Unlocks_FewFreshOnes_SendsOneCardEachWithRarityAndIcon()
    {
        UnlockReport report = new([Achievement("First", 12.34, "i.jpg"), Achievement("Second")], 2, 10);

        List<DiscordNotifier.Embed> embeds = PresenceEmbeds.Unlocks(report, Card, 440, "TF2");

        Assert.Equal(["First", "Second"], embeds.Select(embed => embed.Title));
        Assert.Equal(
            [
                ("Game", "[TF2](https://store.steampowered.com/app/440)"),
                ("Rarity", "12.3 % of players"),
                ("Progress", "**2 / 10** achievements"),
            ],
            embeds[0].Fields);
        Assert.Equal("—", embeds[1].Fields?[1].Value);
        Assert.Equal(
            "https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/440/i.jpg",
            embeds[0].ThumbnailUrl);
    }

    [Fact]
    public void Unlocks_ABurst_SendsOneLineListingTheFirstTen()
    {
        var fresh = Enumerable.Range(1, 12).Select(index => Achievement($"A{index}")).ToList();

        DiscordNotifier.Embed embed = Assert.Single(PresenceEmbeds.Unlocks(new UnlockReport(fresh, 12, 20), Card, 440, "TF2"));

        Assert.Equal("12 achievements unlocked", embed.Title);
        Assert.Equal("A1, A2, A3, A4, A5, A6, A7, A8, A9, A10", embed.Description);
    }

    [Fact]
    public void Unlocks_CompletingTheSet_AddsTheHundredPercentCard()
    {
        UnlockReport report = new([Achievement("Last")], 3, 3);

        List<DiscordNotifier.Embed> embeds = PresenceEmbeds.Unlocks(report, Card, 440, "TF2");

        Assert.Equal(["Last", "All achievements · TF2"], embeds.Select(embed => embed.Title));
        Assert.Equal("https://cdn.akamai.steamstatic.com/steam/apps/440/header.jpg", embeds[1].ImageUrl);
    }
}
