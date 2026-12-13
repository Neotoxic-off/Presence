using Presence.Notifications;
using Xunit;

namespace Presence.Tests;

/// <summary>The Discord markdown of a notification, turned into each service's markup.</summary>
public sealed class MessageTextTests
{
    [Theory]
    [InlineData("**[Epic](https://e.test/?a=1&b=2)**", """<b><a href="https://e.test/?a=1&amp;b=2">Epic</a></b>""")]
    [InlineData("<script>alert(\"x\")</script>", "&lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt;")]
    [InlineData("[click](javascript:alert(1))", "[click](javascript:alert(1))")]
    [InlineData("[evil](https://e.test/\"onmouseover=x)", """<a href="https://e.test/&quot;onmouseover=x">evil</a>""")]
    [InlineData("until <t:1765540800:R>", "until 12 Dec 2025, 12:00 UTC")]
    [InlineData("**unclosed", "**unclosed")]
    [InlineData(@"on **my\_acct** from **\[TAG\] Bob \> me**", "on <b>my_acct</b> from <b>[TAG] Bob &gt; me</b>")]
    public void Html_EscapesEverythingAndRebuildsOnlyWellFormedMarkup(string markdown, string expected)
    {
        Assert.Equal(expected, MessageText.Html(markdown));
    }

    [Theory]
    [InlineData("**[Epic](https://e.test/)** & <b>", "*<https://e.test/|Epic>* &amp; &lt;b&gt;")]
    [InlineData("<t:1765540800:F>", "<!date^1765540800^{date_short_pretty} {time}|12 Dec 2025, 12:00 UTC>")]
    [InlineData(@"on **my\_acct** from **\[TAG\] Bob \> me**", "on *my_acct* from *[TAG] Bob &gt; me*")]
    public void Slack_EscapesControlCharactersAndUsesItsOwnLinksAndDates(string markdown, string expected)
    {
        Assert.Equal(expected, MessageText.Slack(markdown));
    }

    [Theory]
    [InlineData("Free on **[Epic](https://e.test/)** <t:1765540800>", "Free on Epic 12 Dec 2025, 12:00 UTC")]
    [InlineData("<t:99999999999999:R>", "<t:99999999999999:R>")]
    [InlineData(@"on **my\_acct** from **\[TAG\] Bob**, \*not bold\*", "on my_acct from [TAG] Bob, *not bold*")]
    public void Plain_DropsMarkupAndWritesDatesOut(string markdown, string expected)
    {
        Assert.Equal(expected, MessageText.Plain(markdown));
    }

    [Theory]
    [InlineData("abc", 3, "abc")]
    [InlineData("abcd", 3, "ab…")]
    [InlineData("", 3, "")]
    public void Truncate_KeepsWithinTheLimitWithAnEllipsis(string text, int max, string expected)
    {
        Assert.Equal(expected, MessageText.Truncate(text, max));
    }

    [Fact]
    public void JoinHtmlWithin_DropsWholeSectionsAndCountsThem()
    {
        string joined = MessageText.JoinHtmlWithin(["**one**", "two", new string('x', 100)], 40);

        Assert.Equal("<b>one</b>\n\ntwo\n\n…and 1 more", joined);
    }

    [Fact]
    public void Section_OfAnEmbedWithoutLink_UsesAPlainBoldTitle()
    {
        DiscordNotifier.Embed embed = new("T", "D", DiscordNotifier.Gray, Fields: [("F", "V")]);

        Assert.Equal("**T**\nD\n**F**: V", MessageText.Section(embed, withTitle: true));
    }
}
