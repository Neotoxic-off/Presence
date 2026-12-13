using System.Net;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam.Activity;
using Serilog;
using Serilog.Events;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The webhook body is Discord's contract: every field name and the omission
/// of unset ones must stay exactly as Discord expects. Every notification also
/// reaches the in-app feed, and every webhook, whatever the others do.
/// </summary>
public sealed class DiscordNotifierTests : IDisposable
{
    private const string WebhookUrl = "https://discord.com/api/webhooks/1/abc";
    private const string SecondUrl = "https://discord.com/api/webhooks/2/def";

    // System.Text.Json's default encoder escapes these; Discord decodes them.
    private const string EscapedPlus = "\\u002B";

    private readonly StubHttp _discord = new(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-notifier-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private DiscordNotifier Notifier() => NotifierFor(WebhookUrl);

    private DiscordNotifier NotifierFor(params string[] webhookUrls) =>
        TestNotifier.Create(_directory, _discord, new ManualClock(), webhookUrls);

    /// <summary>A notifier over the webhooks of <see cref="_directory"/>, read with <paramref name="secretsKey"/>.</summary>
    private DiscordNotifier NotifierWith(ILogger logger, string secretsKey = "test-key") => new(
        new WebhookStore(
            Path.Combine(_directory, "webhooks.json"), new SecretCipher(secretsKey, Logger.None), new ManualClock(), logger),
        Feed(),
        _discord.CreateClient(string.Empty),
        new ManualClock(),
        logger);

    private NotificationFeed Feed() => new(Path.Combine(_directory, "notifications.json"), new ManualClock(), Logger.None);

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
            $$$"""{"embeds":[{"title":"Title","description":"Description","color":15548997,"timestamp":"2026-12-01T12:00:00.0000000{{{EscapedPlus}}}00:00","footer":{"text":"Footer","icon_url":"https://raw.githubusercontent.com/Neotoxic-off/Presence/master/docs/icon.png"},"url":"https://store.test/app/400","image":{"url":"https://img.test/wide.jpg"},"thumbnail":{"url":"https://img.test/thumb.jpg"},"fields":[{"name":"Game","value":"Portal","inline":true},{"name":"Hours","value":"12","inline":true}],"author":{"name":"alice","icon_url":"https://img.test/avatar.jpg","url":"https://steamcommunity.test/id/alice"}}]}""",
            request.Body);
    }

    [Fact]
    public async Task SendAsync_WithOnlyRequiredFields_OmitsEveryOptionalField()
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal(
            $$$"""{"embeds":[{"title":"T","description":"D","color":9807270,"timestamp":"2026-12-01T12:00:00.0000000{{{EscapedPlus}}}00:00","footer":{"text":"Presence","icon_url":"https://raw.githubusercontent.com/Neotoxic-off/Presence/master/docs/icon.png"}}]}""",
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
    public async Task SendAsync_WithBlankTitleAndDescription_OmitsBoth()
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed(string.Empty, " ", DiscordNotifier.Green, AuthorName: "alice")]);

        string? body = Assert.Single(_discord.Requests).Body;
        Assert.DoesNotContain("\"title\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"description\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_WithInlineFieldsOff_PostsFullWidthFields()
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Orange, Fields: [("Portal", "Refused")], InlineFields: false)]);

        Assert.Contains("""{"name":"Portal","value":"Refused","inline":false}""", Assert.Single(_discord.Requests).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_WithEmptyFieldList_OmitsFields()
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Pink, Fields: [])]);

        Assert.DoesNotContain("fields", Assert.Single(_discord.Requests).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_WithoutWebhook_PostsNothingButKeepsTheNotification()
    {
        await NotifierFor().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Orange)]);

        Assert.Empty(_discord.Requests);
        Assert.Equal("T", Assert.Single(Feed().Page().Items).Title);
    }

    [Fact]
    public async Task NotifyBatch_WithAFeedSummary_KeepsOnlyItInTheFeedButPostsEveryEmbed()
    {
        TaskCompletionSource posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _discord.Respond = _ =>
        {
            posted.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };
        DiscordNotifier.Embed summary = new("Summary", "D", DiscordNotifier.Green);

        Notifier().NotifyBatch([new DiscordNotifier.Embed("Alice", "D", DiscordNotifier.Gray), summary], feedSummary: summary);

        Assert.Equal(["Summary"], Feed().Page().Items.Select(item => item.Title));
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        string? body = Assert.Single(_discord.Requests).Body;
        Assert.Contains("\"Alice\"", body, StringComparison.Ordinal);
        Assert.Contains("\"Summary\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_ToSeveralWebhooks_PostsTheSameMessageToEach()
    {
        await NotifierFor(WebhookUrl, SecondUrl).SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Equal(
            [WebhookUrl, SecondUrl],
            _discord.Requests.Select(request => request.Uri?.ToString()).Order());
        Assert.Single(_discord.Requests.Select(request => request.Body).Distinct());
    }

    [Fact]
    public async Task SendAsync_WhenOneWebhookFails_StillPostsToTheOthers()
    {
        _discord.Respond = request => request.RequestUri?.ToString() == WebhookUrl
            ? throw new HttpRequestException("connection refused")
            : new HttpResponseMessage(HttpStatusCode.NoContent);
        DiscordNotifier.Embed[] embeds = Enumerable.Range(0, 11)
            .Select(index => new DiscordNotifier.Embed($"T{index}", "D", DiscordNotifier.Gray))
            .ToArray();

        await NotifierFor(WebhookUrl, SecondUrl).SendAsync(embeds);

        Assert.Equal(2, _discord.Requests.Count(request => request.Uri?.ToString() == SecondUrl));
    }

    [Fact]
    public async Task SendAsync_WithAWebhookItCannotDecrypt_SkipsItAndWarns()
    {
        _ = NotifierFor(WebhookUrl);
        LogCapture log = new();

        await NotifierWith(log.Logger, secretsKey: "another-key").SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Red)]);

        Assert.Empty(_discord.Requests);
        Assert.Equal(
            ["Integration \"test\" cannot be decrypted with the secrets key; it is skipped"],
            log.Messages(LogEventLevel.Warning));
    }

    [Theory]
    [InlineData(DiscordNotifier.Red, "error")]
    [InlineData(DiscordNotifier.Orange, "warning")]
    [InlineData(DiscordNotifier.Green, "success")]
    [InlineData(DiscordNotifier.Pink, "info")]
    [InlineData(DiscordNotifier.Gray, "info")]
    public async Task SendAsync_KeepsEachEmbedInTheFeedWithTheLevelOfItsColor(uint color, string level)
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed("T", "D", color, Username: "alice")]);

        AppNotification item = Assert.Single(Feed().Page().Items);
        Assert.Equal(("alice", "T", "D", level), (item.Username, item.Title, item.Detail, item.Level));
    }

    [Theory]
    [InlineData("Free on **[Epic](https://store.epicgames.com/p/x)**.", false, "Free on Epic.")]
    [InlineData("", false, "")]
    [InlineData("", true, "Game: Portal · Yesterday: 2 h")]
    public async Task SendAsync_KeepsThePlainTextOfTheDescriptionElseOfTheFields(
        string description, bool withFields, string expected)
    {
        IReadOnlyList<(string, string)>? fields = withFields
            ? [("Game", "[Portal](https://store.test/app/400)"), ("Yesterday", "**2 h**")]
            : null;

        await Notifier().SendAsync([new DiscordNotifier.Embed("T", description, DiscordNotifier.Pink, Fields: fields)]);

        Assert.Equal(expected, Assert.Single(Feed().Page().Items).Detail);
    }

    [Fact]
    public async Task SendAsync_EscapedNames_StayEscapedOnDiscordAndPlainInTheFeed()
    {
        string description = MessagePing.Description("my_acct", "[TAG] Bob");

        await Notifier().SendAsync([new DiscordNotifier.Embed(MessagePing.Title, description, DiscordNotifier.Pink)]);

        Assert.Contains(
            @"""description"":""New message on **my\\_acct** from **\\[TAG\\] Bob**.""",
            Assert.Single(_discord.Requests).Body,
            StringComparison.Ordinal);
        Assert.Equal("New message on my_acct from [TAG] Bob.", Assert.Single(Feed().Page().Items).Detail);
    }

    [Fact]
    public async Task SendAsync_ShortensALongDetail()
    {
        await Notifier().SendAsync([new DiscordNotifier.Embed("T", new string('x', 500), DiscordNotifier.Pink)]);

        string detail = Assert.Single(Feed().Page().Items).Detail;
        Assert.Equal((DiscordNotifier.MaxDetailLength, '…'), (detail.Length, detail[^1]));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task SendTestAsync_PostsToThatWebhookOnlyAndTellsWhetherDiscordAccepted(HttpStatusCode status, bool expected)
    {
        _discord.Respond = _ => new HttpResponseMessage(status);

        DeliveryStatus delivery = await NotifierFor().SendTestAsync(
            new WebhookTarget("id", "Main", WebhookKind.Discord, new WebhookSettings(Url: SecondUrl)));

        Assert.Equal(expected, delivery.Ok);
        Assert.Equal(SecondUrl, Assert.Single(_discord.Requests).Uri?.ToString());
        Assert.Empty(Feed().Page().Items);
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

        Assert.Single(Feed().Page().Items);
        Assert.Equal(WebhookUrl, await posted.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task NotifyBatch_WhenSendingFailsUnexpectedly_LogsTheFailure()
    {
        LogCapture log = new();
        _discord.Respond = _ => throw new InvalidOperationException("broken pipe");
        _ = NotifierFor(WebhookUrl);
        DiscordNotifier notifier = NotifierWith(log.Logger);

        notifier.NotifyBatch([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Red)]);

        LogEvent logged = await log.FirstError.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Notification delivery failed", logged.RenderMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsType<InvalidOperationException>(logged.Exception?.InnerException);
    }
}
