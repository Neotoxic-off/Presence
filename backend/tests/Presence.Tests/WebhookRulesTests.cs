using Presence.Notifications;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Each kind accepts only real endpoints of its service (or, for self-hosted
/// ones, any http(s) server off this machine), and its hint never shows a secret.
/// </summary>
public sealed class WebhookRulesTests
{
    private const string BotToken = "123456789:AAH-secret_part_of_the_bot_token_xyz";
    private const string AppKey = "azGDORePK8gMaC0QOYAMyEEuzJnyUi";
    private const string UserKey = "uQiRzpo4DXghDmr9QzzfQu27cmVRsG";

    private static readonly (WebhookKind Kind, WebhookSettings Settings, string? Expected)[] Cases =
    [
        (WebhookKind.Slack, new(Url: "https://hooks.slack.com/services/T000/B000/XXXX"), null),
        (WebhookKind.Slack, new(Url: "http://hooks.slack.com/services/T000/B000/XXXX"), SlackWebhook.UrlError),
        (WebhookKind.Slack, new(Url: "https://hooks.slack.com.evil.test/services/T/B/X"), SlackWebhook.UrlError),
        (WebhookKind.Slack, new(Url: "https://hooks.slack.com/other/T/B/X"), SlackWebhook.UrlError),
        (WebhookKind.Slack, new(), SlackWebhook.UrlError),
        (WebhookKind.Teams, new(Url: "https://prod-01.westeurope.logic.azure.com:443/workflows/abc/triggers/manual/paths/invoke?sig=s"), null),
        (WebhookKind.Teams, new(Url: "https://default1.ab.environment.api.powerplatform.com/powerautomate/automations/direct/workflows/x"), null),
        (WebhookKind.Teams, new(Url: "https://evil.test/logic.azure.com"), TeamsWebhook.UrlError),
        (WebhookKind.Teams, new(Url: "http://prod-01.westeurope.logic.azure.com/workflows/abc"), TeamsWebhook.UrlError),
        (WebhookKind.Telegram, new(Token: BotToken, ChatId: "-1001234567890"), null),
        (WebhookKind.Telegram, new(Token: BotToken, ChatId: "@presence_news"), null),
        (WebhookKind.Telegram, new(Token: "123:short", ChatId: "1"), TelegramWebhook.TokenError),
        (WebhookKind.Telegram, new(Token: BotToken + "/../x", ChatId: "1"), TelegramWebhook.TokenError),
        (WebhookKind.Telegram, new(ChatId: "1"), TelegramWebhook.TokenError),
        (WebhookKind.Telegram, new(Token: BotToken, ChatId: "12a"), TelegramWebhook.ChatError),
        (WebhookKind.Telegram, new(Token: BotToken), TelegramWebhook.ChatError),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "presence-alerts"), null),
        (WebhookKind.Ntfy, new(Url: "http://192.168.1.10:8080", Topic: "p", Token: "tk_abc"), null),
        (WebhookKind.Ntfy, new(Url: "ftp://ntfy.sh", Topic: "p"), NtfyWebhook.UrlError),
        (WebhookKind.Ntfy, new(Url: "https://user:pass@ntfy.sh", Topic: "p"), NtfyWebhook.UrlError),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh/?x=1", Topic: "p"), NtfyWebhook.UrlError),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "a/b"), NtfyWebhook.TopicError),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: new string('t', 65)), NtfyWebhook.TopicError),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "p", Token: "tk_a\r\nX-Evil: 1"), NtfyWebhook.TokenError),
        (WebhookKind.Gotify, new(Url: "http://gotify.lan/gotify", Token: "AbC.123-x_y"), null),
        (WebhookKind.Gotify, new(Url: "https://gotify.example.test#x", Token: "A"), GotifyWebhook.UrlError),
        (WebhookKind.Gotify, new(Url: "https://gotify.example.test", Token: "a b"), GotifyWebhook.TokenError),
        (WebhookKind.Gotify, new(Url: "https://gotify.example.test"), GotifyWebhook.TokenError),
        (WebhookKind.Pushover, new(Token: AppKey, UserKey: UserKey), null),
        (WebhookKind.Pushover, new(Token: AppKey + "x", UserKey: UserKey), PushoverWebhook.TokenError),
        (WebhookKind.Pushover, new(Token: AppKey, UserKey: "short"), PushoverWebhook.UserKeyError),
        (WebhookKind.Generic, new(Url: "http://10.0.0.2:9000/hook?token=t"), null),
        (WebhookKind.Generic, new(Url: "https://example.test/" + new string('p', WebhookRules.MaxUrlLength)), GenericWebhook.UrlError),
        (WebhookKind.Generic, new(Url: "file:///etc/passwd"), GenericWebhook.UrlError),
        (WebhookKind.Generic, new(Url: "not a url"), GenericWebhook.UrlError),
    ];

    private static readonly (WebhookKind Kind, WebhookSettings Settings, string Expected, string Secret)[] Hints =
    [
        (WebhookKind.Discord, new(Url: "https://discord.com/api/webhooks/123456789/SECRET"), "discord.com/…/6789", "SECRET"),
        (WebhookKind.Slack, new(Url: "https://hooks.slack.com/services/T000/B0C1D2/SECRET"), "hooks.slack.com/…/C1D2", "SECRET"),
        (WebhookKind.Teams, new(Url: "https://prod-01.westeurope.logic.azure.com/workflows/abc?sig=SECRET"), "prod-01.westeurope.logic.azure.com", "SECRET"),
        (WebhookKind.Telegram, new(Token: BotToken, ChatId: "-100123"), "chat -100123", "secret"),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "SECRETtopic", Token: "tk_SECRET"), "ntfy.sh/…pic", "SECRET"),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "abcdefgh"), "ntfy.sh/…", "fgh"),
        (WebhookKind.Ntfy, new(Url: "https://ntfy.sh", Topic: "p"), "ntfy.sh/…", "p"),
        (WebhookKind.Gotify, new(Url: "http://gotify.lan:8080/gotify/", Token: "SECRET"), "gotify.lan:8080/gotify", "SECRET"),
        (WebhookKind.Pushover, new(Token: AppKey, UserKey: UserKey), "user …VRsG", "uQiRzpo4"),
        (WebhookKind.Generic, new(Url: "https://hooks.test/in/SECRET", SigningSecret: "SECRET"), "hooks.test · signed", "SECRET"),
        (WebhookKind.Generic, new(Url: "https://hooks.test/in/SECRET"), "hooks.test", "SECRET"),
    ];

    public static TheoryData<int> CaseIndexes => new(Enumerable.Range(0, Cases.Length));

    public static TheoryData<int> HintIndexes => new(Enumerable.Range(0, Hints.Length));

    [Theory]
    [MemberData(nameof(CaseIndexes))]
    public void Problem_AcceptsOnlyTheSettingsOfItsService(int index)
    {
        (WebhookKind kind, WebhookSettings settings, string? expected) = Cases[index];

        Assert.Equal(expected, WebhookServices.Of(kind).Problem(settings));
    }

    [Theory]
    [MemberData(nameof(HintIndexes))]
    public void Hint_TellsIntegrationsApartWithoutASecret(int index)
    {
        (WebhookKind kind, WebhookSettings settings, string expected, string secret) = Hints[index];

        string hint = WebhookServices.Of(kind).Hint(settings);

        Assert.Equal(expected, hint);
        Assert.DoesNotContain(secret, hint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://localhost:2586", false)]
    [InlineData("http://LocalHost./", false)]
    [InlineData("http://127.0.0.1:8080", false)]
    [InlineData("http://127.8.9.10", false)]
    [InlineData("http://[::1]:8080", false)]
    [InlineData("http://[::ffff:127.0.0.1]", false)]
    [InlineData("http://169.254.169.254/latest", false)]
    [InlineData("http://[fe80::1]", false)]
    [InlineData("http://0.0.0.0:8080", false)]
    [InlineData("http://0.1.2.3", false)]
    [InlineData("http://[::]", false)]
    [InlineData("http://192.168.1.10:8080", true)]
    [InlineData("http://10.0.0.2", true)]
    [InlineData("http://[fd00::2]", true)]
    [InlineData("https://ntfy.example.test", true)]
    public void Problem_OfASelfHostedService_RefusesThisMachineAndLinkLocalButAllowsTheLan(string url, bool allowed)
    {
        string?[] problems =
        [
            WebhookServices.Of(WebhookKind.Generic).Problem(new(Url: url)),
            WebhookServices.Of(WebhookKind.Ntfy).Problem(new(Url: url, Topic: "presence")),
            WebhookServices.Of(WebhookKind.Gotify).Problem(new(Url: url, Token: "AbC.123")),
        ];

        string?[] refused = [GenericWebhook.UrlError, NtfyWebhook.UrlError, GotifyWebhook.UrlError];
        Assert.Equal(allowed ? [null, null, null] : refused, problems);
    }

    [Fact]
    public void NewSigningSecret_IsRandomHex()
    {
        string first = GenericWebhook.NewSigningSecret();

        Assert.Matches("^[0-9a-f]{64}$", first);
        Assert.NotEqual(first, GenericWebhook.NewSigningSecret());
    }
}
