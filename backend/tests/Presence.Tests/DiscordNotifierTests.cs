using System.Net;
using Presence.Notifications;
using Serilog.Events;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The webhook body is Discord's contract: every field name and the omission
/// of unset ones must stay exactly as Discord expects.
/// </summary>
public sealed class DiscordNotifierTests
{
    private const string WebhookUrl = "https://discord.test/api/webhooks/1/abc";

    // System.Text.Json's default encoder escapes these; Discord decodes them.
    private const string EscapedPlus = "\\u002B";
    private const string EscapedMiddleDot = "\\u00B7";

    private readonly StubHttp _discord = new(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

    private DiscordNotifier Notifier(string? webhookUrl = WebhookUrl) =>
        new(webhookUrl, _discord.CreateClient(string.Empty), new ManualClock(), Logger.None);

    [Fact]
    public async Task SendAsync_WithEveryField_PostsTheFullEmbed()
    {
        DiscordNotifier.Embed embed = new(
            "Title",
            "Description",
            DiscordNotifier.Red,
            ImageUrl: "https://img.test/wide.jpg",
            ThumbnailUrl: "https://img.test/thumb.jpg",
            Fields: [("Game", "Portal"), ("Hours", "12")],
            AuthorName: "alice",
            AuthorAvatarUrl: "https://img.test/avatar.jpg",
            AuthorUrl: "https://steamcommunity.test/id/alice",
            Url: "https://store.test/app/400",
            FooterText: "Footer");

        await Notifier().SendAsync([embed]);

        RecordedRequest request = Assert.Single(_discord.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(WebhookUrl, request.Uri?.ToString());
        Assert.Equal(
            $$$"""{"embeds":[{"title":"Title","description":"Description","color":15548997,"timestamp":"2026-12-01T12:00:00.0000000{{{EscapedPlus}}}00:00","footer":{"text":"Footer"},"url":"https://store.test/app/400","image":{"url":"https://img.test/wide.jpg"},"thumbnail":{"url":"https://img.test/thumb.jpg"},"fields":[{"name":"Game","value":"Portal","inline":true},{"name":"Hours","value":"12","inline":true}],"author":{"name":"alice","icon_url":"https://img.test/avatar.jpg","url":"https://steamcommunity.test/id/alice"}}]}""",
            request.Body);
    }

    [Fact]
    public async Task SendAsync_WithOnlyRequiredFields_OmitsEveryOptionalField()
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal(
            $$$"""{"embeds":[{"title":"T","description":"D","color":9807270,"timestamp":"2026-12-01T12:00:00.0000000{{{EscapedPlus}}}00:00","footer":{"text":"Presence {{{EscapedMiddleDot}}} Steam"}}]}""",
            Assert.Single(_discord.Requests).Body);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", "")]
    public async Task SendAsync_WithBlankAuthorLinks_KeepsOnlyTheAuthorName(string? avatarUrl, string? authorUrl)
    {
        DiscordNotifier.Embed embed = new(
            "T", "D", DiscordNotifier.Green, AuthorName: "alice", AuthorAvatarUrl: avatarUrl, AuthorUrl: authorUrl);

        await Notifier().SendAsync([embed]);

        Assert.EndsWith(""","author":{"name":"alice"}}]}""", Assert.Single(_discord.Requests).Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SendAsync_WithBlankAuthorName_OmitsTheAuthor(string? authorName)
    {
        DiscordNotifier.Embed embed = new(
            "T", "D", DiscordNotifier.Green, AuthorName: authorName, AuthorAvatarUrl: "https://img.test/a.jpg");

        await Notifier().SendAsync([embed]);

        Assert.DoesNotContain("author", Assert.Single(_discord.Requests).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_WithEmptyFieldList_OmitsFields()
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Pink, Fields: [])]);

        Assert.DoesNotContain("fields", Assert.Single(_discord.Requests).Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task SendAsync_WithoutWebhookUrl_SendsNothing(string? webhookUrl)
    {
        await Notifier(webhookUrl).SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Orange)]);

        Assert.Empty(_discord.Requests);
    }

    [Fact]
    public async Task SendAsync_WithNoEmbeds_SendsNothing()
    {
        await Notifier().SendAsync([]);

        Assert.Empty(_discord.Requests);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(10, 1)]
    [InlineData(11, 2)]
    [InlineData(25, 3)]
    public async Task SendAsync_SplitsEmbedsIntoMessagesOfTen(int embedCount, int expectedMessages)
    {
        DiscordNotifier.Embed[] embeds = Enumerable.Range(0, embedCount)
            .Select(index => new DiscordNotifier.Embed($"T{index}", "D", DiscordNotifier.Gray))
            .ToArray();

        await Notifier().SendAsync(embeds);

        Assert.Equal(expectedMessages, _discord.Requests.Count);
    }

    [Fact]
    public async Task SendAsync_WhenDiscordRejectsAMessage_StillSendsTheNextOne()
    {
        _discord.Respond = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        DiscordNotifier.Embed[] embeds = Enumerable.Range(0, 11)
            .Select(index => new DiscordNotifier.Embed($"T{index}", "D", DiscordNotifier.Gray))
            .ToArray();

        await Notifier().SendAsync(embeds);

        Assert.Equal(2, _discord.Requests.Count);
    }

    [Fact]
    public async Task SendAsync_WhenTheNetworkFails_DoesNotThrow()
    {
        _discord.Respond = _ => throw new HttpRequestException("connection refused");

        Exception? failure = await Record.ExceptionAsync(
            () => Notifier().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Red)]));

        Assert.Null(failure);
    }

    [Fact]
    public async Task NotifyBatch_PostsInTheBackground()
    {
        TaskCompletionSource<string?> posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _discord.Respond = request =>
        {
            posted.TrySetResult(request.RequestUri?.ToString());
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };

        Notifier().NotifyBatch([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Red)]);

        Assert.Equal(WebhookUrl, await posted.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task SendAsync_WithAWebhookThatIsNotAnAbsoluteUrl_SendsNothingAndWarnsOnce()
    {
        LogCapture log = new();
        DiscordNotifier notifier = new("not a url", _discord.CreateClient(string.Empty), new ManualClock(), log.Logger);

        await notifier.SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Red)]);

        Assert.Empty(_discord.Requests);
        Assert.Equal(
            ["Discord webhook URL is not an absolute http(s) URL; notifications are off"],
            log.Messages(LogEventLevel.Warning));
    }

    [Fact]
    public async Task NotifyBatch_WhenSendingFailsUnexpectedly_LogsTheFailure()
    {
        LogCapture log = new();
        _discord.Respond = _ => throw new InvalidOperationException("broken pipe");
        DiscordNotifier notifier = new(WebhookUrl, _discord.CreateClient(string.Empty), new ManualClock(), log.Logger);

        notifier.NotifyBatch([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Red)]);

        LogEvent logged = await log.FirstError.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Discord notification failed", logged.RenderMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsType<InvalidOperationException>(logged.Exception?.InnerException);
    }
}
