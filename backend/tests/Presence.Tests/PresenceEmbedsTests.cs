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
    public void GameLinks_ListsFiveGamesThenHowManyMore()
    {
        string links = PresenceEmbeds.GameLinks([1, 2, 3, 4, 5, 6, 7], appId => $"G{appId}");

        Assert.Equal(
            "[G1](https://store.steampowered.com/app/1), [G2](https://store.steampowered.com/app/2), "
            + "[G3](https://store.steampowered.com/app/3), [G4](https://store.steampowered.com/app/4), "
            + "[G5](https://store.steampowered.com/app/5) *+2 more*",
            links);
    }

    [Fact]
    public void GameLinks_UpToFiveGames_AddsNoCount()
    {
        Assert.Equal("[G1](https://store.steampowered.com/app/1)", PresenceEmbeds.GameLinks([1], appId => $"G{appId}"));
    }

    [Fact]
    public void StatsFields_WithAGoalAndOtherApps_ShowsProgressAndTheCount()
    {
        List<(string Name, string Value)> fields =
            PresenceEmbeds.StatsFields(new PlaytimeSummary(440, "TF2", 90, 120, 2, 3));

        Assert.Equal(
            [
                ("Game", "[TF2](https://store.steampowered.com/app/440) *+2 more*"),
                ("Emulated", "**1.5 h**"),
                ("On Steam", "**2 h**"),
                ("Goal", "▰▰▱▱▱ 50 % of 3 h"),
            ],
            fields);
    }

    [Fact]
    public void StatsFields_WithoutGoalOrSteamTime_ShowsADash()
    {
        List<(string Name, string Value)> fields =
            PresenceEmbeds.StatsFields(new PlaytimeSummary(440, "TF2", 5, null, 0, 0));

        Assert.Equal(
            [
                ("Game", "[TF2](https://store.steampowered.com/app/440)"),
                ("Emulated", "**5 min**"),
                ("On Steam", "—"),
            ],
            fields);
    }

    [Fact]
    public void StatsFields_PastTheGoal_CapsAtAHundredPercent()
    {
        List<(string Name, string Value)> fields =
            PresenceEmbeds.StatsFields(new PlaytimeSummary(440, "TF2", 600, null, 0, 1));

        Assert.Equal(("Goal", "▰▰▰▰▰ 100 % of 1 h"), fields[^1]);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("abc.jpg", "https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/440/abc.jpg")]
    public void AchievementIconUrl_PointsAtTheCdnWhenTheIconIsKnown(string? icon, string? expected) =>
        Assert.Equal(expected, PresenceEmbeds.AchievementIconUrl(440, Achievement("A", icon: icon)));

    [Fact]
    public void Embed_OfAKnownPlayer_LinksTheProfileAndShowsTheDefaultAvatarUntilKnown()
    {
        DiscordNotifier.Embed embed = Card.Embed("T", "D", DiscordNotifier.Green, titleUrl: "https://store/440");

        Assert.Equal(
            ("Alice", DefaultAvatar, DefaultAvatar, "https://steamcommunity.com/profiles/76561198000000000", "https://store/440"),
            (embed.AuthorName, embed.AuthorAvatarUrl, embed.ThumbnailUrl, embed.AuthorUrl, embed.Url));
    }

    [Fact]
    public void Embed_BeforeTheSteamIdIsKnown_HasNoProfileLink()
    {
        DiscordNotifier.Embed embed = new PlayerCard("alice", "abc", null).Embed("T", "D", DiscordNotifier.Green);

        Assert.Null(embed.AuthorUrl);
        Assert.Equal("https://avatars.akamai.steamstatic.com/abc_full.jpg", embed.ThumbnailUrl);
    }

    [Fact]
    public void Unlocks_FewFreshOnes_SendsOneCardEachWithRarityAndIcon()
    {
        UnlockReport report = new([Achievement("First", 12.34, "i.jpg"), Achievement("Second")], 2, 10);

        List<DiscordNotifier.Embed> embeds = PresenceEmbeds.Unlocks(report, Card, 440, "TF2");

        Assert.Equal(["🏆 First", "🏆 Second"], embeds.Select(embed => embed.Title));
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

        Assert.Equal("🏆 12 achievements unlocked", embed.Title);
        Assert.Equal("A1, A2, A3, A4, A5, A6, A7, A8, A9, A10", embed.Description);
    }

    [Fact]
    public void Unlocks_CompletingTheSet_AddsTheHundredPercentCard()
    {
        UnlockReport report = new([Achievement("Last")], 3, 3);

        List<DiscordNotifier.Embed> embeds = PresenceEmbeds.Unlocks(report, Card, 440, "TF2");

        Assert.Equal(["🏆 Last", "💯 100 % achievements"], embeds.Select(embed => embed.Title));
        Assert.Equal("https://cdn.akamai.steamstatic.com/steam/apps/440/header.jpg", embeds[1].ImageUrl);
    }
}
