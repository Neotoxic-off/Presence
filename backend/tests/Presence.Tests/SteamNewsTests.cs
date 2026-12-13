using Presence.Steam.Insights;
using Xunit;

namespace Presence.Tests;

/// <summary>GetNewsForApp answers as plain text: no HTML, BBCode or unsafe link reaches the frontend.</summary>
public sealed class SteamNewsTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("<p>Fixed <b>crash</b> on start</p>", "Fixed crash on start")]
    [InlineData("<script>alert(1)</script>Patch", "alert(1) Patch")]
    [InlineData("[h1]Update 1.2[/h1][list][*]New map[/list]", "Update 1.2 New map")]
    [InlineData("See [url=https://example.com]the notes[/url]", "See the notes")]
    [InlineData("{STEAM_CLAN_IMAGE}/123/abc.png Hello", "Hello")]
    [InlineData("Tom &amp; Jerry &lt;3", "Tom & Jerry <3")]
    [InlineData("  lots \n\n of\tspace ", "lots of space")]
    [InlineData("Cut here <a href=\"https://exa", "Cut here")]
    [InlineData("Cut here [url=https://exa", "Cut here")]
    public void ToPlainText_StripsMarkupAndDecodesEntities(string? raw, string expected) =>
        Assert.Equal(expected, SteamNews.ToPlainText(raw, 100));

    [Fact]
    public void ToPlainText_LongText_IsCutWithAnEllipsis()
    {
        string text = SteamNews.ToPlainText(new string('a', 50), 10);

        Assert.Equal("aaaaaaaaa…", text);
    }

    [Fact]
    public void ToPlainText_HugeInput_IsCutToTheLimit() =>
        Assert.Equal(
            SteamNews.MaxSummaryLength,
            SteamNews.ToPlainText(new string('a', 100_000), SteamNews.MaxSummaryLength).Length);

    [Fact]
    public void Parse_ReadsItemsNewestFirst_AsPlainText()
    {
        const string body = """
            {"appnews":{"appid":730,"newsitems":[
              {"gid":"1","title":"Old &amp; tired","url":"https://store.steampowered.com/news/1","contents":"<b>old</b>","date":1765000000},
              {"gid":"2","title":"New","url":"javascript:alert(1)","contents":"[b]new[/b]","date":1765500000},
              {"title":"No gid","date":1765600000}
            ]}}
            """;

        IReadOnlyList<NewsItem> items = SteamNews.Parse(body);

        Assert.Equal(["2", "1"], items.Select(item => item.Gid));
        Assert.Equal(new NewsItem("2", "New", null, DateTimeOffset.FromUnixTimeSeconds(1765500000), "new"), items[0]);
        Assert.Equal("Old & tired", items[1].Title);
        Assert.Equal("https://store.steampowered.com/news/1", items[1].Url);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"appnews":{"appid":1}}""")]
    [InlineData("""{"appnews":{"newsitems":{}}}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""{"appnews":[]}""")]
    [InlineData("""{"appnews":{"newsitems":[1,"x",null,[]]}}""")]
    [InlineData("""{"appnews":{"newsitems":[{"gid":123,"title":"numeric gid"}]}}""")]
    public void Parse_NoItems_IsEmpty(string body) => Assert.Empty(SteamNews.Parse(body));

    [Fact]
    public void UrlOf_AsksForThreeBoundedAnnouncements() =>
        Assert.Equal(
            "https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid=730&count=3&maxlength=600&feeds=steam_community_announcements",
            SteamNews.UrlOf(730).AbsoluteUri);
}
