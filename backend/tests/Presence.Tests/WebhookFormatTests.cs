using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Presence.Notifications;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Each service's body is its contract: a rich two-embed batch is compared
/// with a golden body per kind (Fixtures/Webhooks), and each service's limits
/// hold however long the notification.
/// </summary>
public sealed class WebhookFormatTests
{
    private const string TelegramToken = "123456789:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string PushoverToken = "azGDORePK8gMaC0QOYAMyEEuzJnyUi";
    private const string UserKey = "uQiRzpo4DXghDmr9QzzfQu27cmVRsG";

    private static readonly DiscordNotifier.Embed Rich = new(
        "Portal & co",
        "Free on **[Epic](https://store.test/p?a=1&b=2)** until <t:1765540800:R>.",
        DiscordNotifier.Orange,
        ImageUrl: "https://img.test/header.jpg",
        ThumbnailUrl: "https://img.test/thumb.jpg",
        Fields: [("Game", "[Portal](https://store.test/app/400)"), ("Hours", "**12**")],
        AuthorName: "alice",
        AuthorAvatarUrl: "https://img.test/avatar.jpg",
        AuthorUrl: "https://steamcommunity.test/id/alice",
        Url: "https://store.test/app/400");

    private static readonly DiscordNotifier.Embed Simple = new("Second <b>", "Two", DiscordNotifier.Green);

    private static readonly WebhookSettings Settings = new(
        Url: "https://example.test/hook",
        Token: TelegramToken,
        ChatId: "-100123",
        Topic: "presence",
        UserKey: UserKey,
        SigningSecret: "secret");

    public static TheoryData<string, string, string?, string?> Destinations => new()
    {
        { nameof(WebhookKind.Discord), "https://example.test/hook", null, null },
        { nameof(WebhookKind.Slack), "https://example.test/hook", null, null },
        { nameof(WebhookKind.Teams), "https://example.test/hook", null, null },
        { nameof(WebhookKind.Telegram), $"https://api.telegram.org/bot{TelegramToken}/sendMessage", null, null },
        { nameof(WebhookKind.Ntfy), "https://example.test/hook/", "Authorization", $"Bearer {TelegramToken}" },
        { nameof(WebhookKind.Gotify), "https://example.test/hook/message", "X-Gotify-Key", TelegramToken },
        { nameof(WebhookKind.Pushover), "https://api.pushover.net/1/messages.json", null, null },
        { nameof(WebhookKind.Generic), "https://example.test/hook", GenericWebhook.SignatureHeader, "sha256=9c709eb42ff637e4c60528b7421f6696ee05bedb4372d57bfefbe6f574a2e605" },
    };

    [Theory]
    [InlineData(nameof(WebhookKind.Discord))]
    [InlineData(nameof(WebhookKind.Slack))]
    [InlineData(nameof(WebhookKind.Teams))]
    [InlineData(nameof(WebhookKind.Telegram))]
    [InlineData(nameof(WebhookKind.Ntfy))]
    [InlineData(nameof(WebhookKind.Gotify))]
    [InlineData(nameof(WebhookKind.Pushover))]
    [InlineData(nameof(WebhookKind.Generic))]
    public void Format_OfARichBatch_MatchesTheGoldenBody(string kindName)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        string golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Webhooks", $"{kindName}.json")).TrimEnd();

        OutboundRequest request = Assert.Single(Format(kind, Rich, Simple));

        Assert.Equal(golden, request.Body);
    }

    [Theory]
    [MemberData(nameof(Destinations))]
    public void Format_PostsToTheServiceWithItsCredentialHeader(string kindName, string url, string? header, string? value)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        OutboundRequest request = Assert.Single(Format(kind, Rich, Simple));

        Assert.Equal(new Uri(url), request.Url);
        Assert.Equal(
            header is null ? [] : [new KeyValuePair<string, string>(header, value ?? string.Empty)],
            request.Headers ?? new Dictionary<string, string>());
    }

    [Theory]
    [InlineData(nameof(WebhookKind.Discord))]
    [InlineData(nameof(WebhookKind.Slack))]
    [InlineData(nameof(WebhookKind.Teams))]
    [InlineData(nameof(WebhookKind.Telegram))]
    [InlineData(nameof(WebhookKind.Ntfy))]
    [InlineData(nameof(WebhookKind.Gotify))]
    [InlineData(nameof(WebhookKind.Pushover))]
    [InlineData(nameof(WebhookKind.Generic))]
    public void Format_OfNoEmbed_PostsNothing(string kindName)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        Assert.Empty(Format(kind));
    }

    [Fact]
    public void Generic_WithoutASigningSecret_SendsNoSignature()
    {
        OutboundRequest request = Assert.Single(WebhookServices.Of(WebhookKind.Generic).Format([Simple], Settings with { SigningSecret = null }, ManualClock.Start));

        Assert.Null(request.Headers);
    }

    [Fact]
    public void Generic_Signature_IsTheHmacOfTheExactBody()
    {
        OutboundRequest request = Assert.Single(Format(WebhookKind.Generic, Simple));

        Assert.Equal(GenericWebhook.Signature("secret", request.Body), request.Headers?[GenericWebhook.SignatureHeader]);
        Assert.NotEqual(GenericWebhook.Signature("other", request.Body), request.Headers?[GenericWebhook.SignatureHeader]);
    }

    [Theory]
    [InlineData(nameof(WebhookKind.Discord), 10, 1)]
    [InlineData(nameof(WebhookKind.Discord), 11, 2)]
    [InlineData(nameof(WebhookKind.Slack), 5, 1)]
    [InlineData(nameof(WebhookKind.Slack), 6, 2)]
    [InlineData(nameof(WebhookKind.Teams), 5, 1)]
    [InlineData(nameof(WebhookKind.Teams), 11, 3)]
    [InlineData(nameof(WebhookKind.Telegram), 30, 1)]
    [InlineData(nameof(WebhookKind.Ntfy), 30, 1)]
    [InlineData(nameof(WebhookKind.Gotify), 30, 1)]
    [InlineData(nameof(WebhookKind.Pushover), 30, 1)]
    [InlineData(nameof(WebhookKind.Generic), 30, 1)]
    public void Format_OfABigBatch_GroupsEmbedsWithinEachServiceLimit(string kindName, int embeds, int expectedPosts)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        DiscordNotifier.Embed[] batch = [.. Enumerable.Range(0, embeds).Select(index => Simple with { Title = $"T{index}" })];

        Assert.Equal(expectedPosts, Format(kind, batch).Count);
    }

    [Theory]
    [InlineData(nameof(WebhookKind.Telegram), "text", 4096)]
    [InlineData(nameof(WebhookKind.Pushover), "message", 1024)]
    [InlineData(nameof(WebhookKind.Ntfy), "message", 3500)]
    [InlineData(nameof(WebhookKind.Gotify), "message", 4000)]
    public void Format_OfALongBatch_StaysWithinTheMessageLimit(string kindName, string property, int limit)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        DiscordNotifier.Embed[] batch = [.. Enumerable.Range(0, 40).Select(index => Rich with { Title = $"Account {index}", Description = new string('x', 900) })];

        string message = BodyProperty(Assert.Single(Format(kind, batch)), property);

        Assert.InRange(message.Length, 1, limit);
    }

    [Theory]
    [InlineData(nameof(WebhookKind.Telegram), "text", 4096)]
    [InlineData(nameof(WebhookKind.Pushover), "message", 1024)]
    public void Format_OfOneEmbedTooLongInHtml_SendsItAsShortenedEscapedText(string kindName, string property, int limit)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        DiscordNotifier.Embed huge = Simple with { Description = new string('"', 3000), Fields = [.. Enumerable.Range(0, 25).Select(index => ($"F{index}", new string('&', 300)))] };

        string message = BodyProperty(Assert.Single(Format(kind, huge)), property);

        Assert.InRange(message.Length, 1, limit);
        Assert.DoesNotContain("<b>", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Slack_WithManyFields_KeepsTwoSectionsOfTen()
    {
        DiscordNotifier.Embed embed = Simple with { Fields = [.. Enumerable.Range(0, 25).Select(index => ($"F{index}", "v"))] };

        string body = Assert.Single(Format(WebhookKind.Slack, embed)).Body;

        Assert.Contains("*F19*", body, StringComparison.Ordinal);
        Assert.DoesNotContain("*F20*", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Pushover_WithOnlyATitle_StillSendsAMessage()
    {
        string message = BodyProperty(Assert.Single(Format(WebhookKind.Pushover, new DiscordNotifier.Embed("Only <title>", string.Empty, DiscordNotifier.Red))), "message");

        Assert.Equal("Only &lt;title&gt;", message);
    }

    [Theory]
    [InlineData(nameof(WebhookKind.Ntfy), "priority", 4)]
    [InlineData(nameof(WebhookKind.Gotify), "priority", 8)]
    [InlineData(nameof(WebhookKind.Pushover), "priority", 1)]
    public void Format_OfAnError_RaisesThePriority(string kindName, string property, int expected)
    {
        WebhookKind kind = Enum.Parse<WebhookKind>(kindName);
        OutboundRequest request = Assert.Single(Format(kind, Simple with { Color = DiscordNotifier.Red }));

        Assert.Equal(expected, System.Text.Json.JsonDocument.Parse(request.Body).RootElement.GetProperty(property).GetInt32());
    }

    [Fact]
    public void Telegram_WithoutAnImage_TurnsTheLinkPreviewOff()
    {
        string body = Assert.Single(Format(WebhookKind.Telegram, Simple)).Body;

        Assert.Contains("""
            "link_preview_options":{"is_disabled":true}
            """, body, StringComparison.Ordinal);
    }

    [Fact]
    public void Discord_EveryEmbedOfEveryMessage_CarriesTheAppIconInItsFooter()
    {
        DiscordNotifier.Embed[] batch = [Rich, Simple with { FooterText = "Custom" }, .. Enumerable.Repeat(Simple, 10)];

        string?[] icons = [.. Format(WebhookKind.Discord, batch)
            .SelectMany(request => JsonNode.Parse(request.Body)?["embeds"]?.AsArray() ?? [])
            .Select(embed => embed?["footer"]?["icon_url"]?.GetValue<string>())];

        Assert.Equal(batch.Length, icons.Length);
        Assert.All(icons, icon => Assert.Equal(DiscordWebhook.IconUrl, icon));
    }

    [Theory]
    [InlineData(nameof(WebhookKind.Telegram), "href=\"(https?://[^\"]+)\"")]
    [InlineData(nameof(WebhookKind.Slack), @"<(https?://[^|>]+)\|")]
    [InlineData(nameof(WebhookKind.Teams), @"\]\((https?://[^)\s]+)\)")]
    public void Format_OfATitleAndAuthorHoldingALink_LinksOnlyTheProducerUrls(string kindName, string linkPattern)
    {
        const string StoreUrl = "https://store.test/app/400";
        const string ProfileUrl = "https://steamcommunity.test/id/alice";
        DiscordNotifier.Embed embed = Simple with
        {
            Title = "Goal reached · x](https://e.vil",
            AuthorName = "a](https://e.vil",
            AuthorUrl = ProfileUrl,
            Url = StoreUrl,
            Fields = [("[y](https://e.vil)", "v")],
        };

        string texts = string.Join('\n', TextsOf(JsonNode.Parse(Assert.Single(Format(Enum.Parse<WebhookKind>(kindName), embed)).Body)));
        string[] targets = [.. Regex.Matches(texts, linkPattern).Select(match => match.Groups[1].Value).Distinct()];

        Assert.Contains(StoreUrl, targets);
        Assert.Empty(targets.Except([StoreUrl, ProfileUrl]));
    }

    [Theory]
    [InlineData(nameof(WebhookKind.Teams), "Counter-Strike 2", "[Counter-Strike 2](https://store.steampowered.com/app/730) is free.")]
    [InlineData(nameof(WebhookKind.Generic), "Counter-Strike 2", "[Counter-Strike 2](https://store.steampowered.com/app/730) is free.")]
    [InlineData(nameof(WebhookKind.Teams), "x](https://e.vil", "[x)(https://e.vil](https://store.steampowered.com/app/730) is free.")]
    [InlineData(nameof(WebhookKind.Generic), "x](https://e.vil", "[x)(https://e.vil](https://store.steampowered.com/app/730) is free.")]
    public void Format_OfAnEscapedGameName_ShowsThePlainNameLinkedOnlyToItsStorePage(string kindName, string name, string expected)
    {
        DiscordNotifier.Embed embed = Simple with { Description = $"{PresenceEmbeds.StoreLink(730, name)} is free." };

        IEnumerable<string> texts = TextsOf(JsonNode.Parse(Assert.Single(Format(Enum.Parse<WebhookKind>(kindName), embed)).Body));

        Assert.Contains(expected, texts);
    }

    private static IEnumerable<string> TextsOf(JsonNode? node) => node switch
    {
        JsonObject properties => properties.SelectMany(property => TextsOf(property.Value)),
        JsonArray items => items.SelectMany(TextsOf),
        JsonValue value when value.TryGetValue(out string? text) => [text],
        _ => [],
    };

    [Fact]
    public void Format_OfAHeartbeat_PostsOneEmptyPingWhateverTheEmbeds()
    {
        OutboundRequest request = Assert.Single(Format(WebhookKind.Heartbeat, Rich, Simple));

        Assert.Equal(new OutboundRequest(new Uri("https://example.test/hook"), string.Empty), request);
    }

    [Theory]
    [InlineData("https://hc-ping.com/abc", null)]
    [InlineData("http://kuma.lan:3001/api/push/abc", null)]
    [InlineData("https://localhost/ping", HeartbeatWebhook.UrlError)]
    [InlineData("ftp://hc-ping.com/abc", HeartbeatWebhook.UrlError)]
    public void Problem_OfAHeartbeat_AcceptsAWebUrlOnly(string url, string? expected) =>
        Assert.Equal(expected, WebhookServices.Of(WebhookKind.Heartbeat).Problem(new(Url: url)));

    [Fact]
    public void Hint_OfAHeartbeat_ShowsTheHostOnly() =>
        Assert.Equal("hc-ping.com", WebhookServices.Of(WebhookKind.Heartbeat).Hint(new(Url: "https://hc-ping.com/secret-uuid")));

    private static IReadOnlyList<OutboundRequest> Format(WebhookKind kind, params DiscordNotifier.Embed[] embeds) =>
        WebhookServices.Of(kind).Format(
            embeds,
            kind is WebhookKind.Pushover ? Settings with { Token = PushoverToken } : Settings,
            ManualClock.Start);

    private static string BodyProperty(OutboundRequest request, string property) =>
        System.Text.Json.JsonDocument.Parse(request.Body).RootElement.GetProperty(property).GetString() ?? string.Empty;
}
