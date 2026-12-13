using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Api;
using Presence.Notifications;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The webhook and notification API on a real host: every status code, and a
/// webhook URL that goes in once and never appears in any answer.
/// </summary>
public sealed class WebhookEndpointsTests : ApiTest
{
    private const string Token = "TOKEN-never-shown";
    private const string Url = "https://discord.com/api/webhooks/987654321/" + Token;
    private const string OtherUrl = "https://discord.com/api/webhooks/5/other";

    private static Uri Path(string path) => new(path, UriKind.Relative);

    [Fact]
    public async Task List_AtFirst_IsEmpty()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(Path("/api/settings/webhooks"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Add_Returns201WithTheEntryAndNoPartOfTheUrl()
    {
        using HttpResponseMessage response = await AddAsync("  Main  ", $" {Url} ");

        string created = await response.Content.ReadAsStringAsync();
        string listed = await Host.Client.GetStringAsync(Path("/api/settings/webhooks"));
        JsonElement entry = JsonDocument.Parse(created).RootElement;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            ("Main", "discord.com/…/4321"),
            (entry.GetProperty("name").GetString(), entry.GetProperty("hint").GetString()));
        Assert.Equal(
            ["createdAt", "enabled", "hint", "id", "kind", "lastDelivery", "name"],
            entry.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal($"/api/settings/webhooks/{entry.GetProperty("id").GetString()}", response.Headers.Location?.ToString());
        Assert.All([created, listed], body =>
        {
            Assert.DoesNotContain(Token, body, StringComparison.Ordinal);
            Assert.DoesNotContain("api/webhooks", body, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("""{"url":"https://discord.com/api/webhooks/1/t"}""", WebhookStore.NameError)]
    [InlineData("""{"name":"   ","url":"https://discord.com/api/webhooks/1/t"}""", WebhookStore.NameError)]
    [InlineData("""{"name":"Main"}""", DiscordWebhook.UrlError)]
    [InlineData("""{"name":"Main","url":"http://127.0.0.1/api/webhooks/1/t"}""", DiscordWebhook.UrlError)]
    [InlineData("""{"name":"Main","url":"https://discord.com.evil.example/api/webhooks/1/t"}""", DiscordWebhook.UrlError)]
    public async Task Add_WithAnInvalidNameOrUrl_Returns400WithTheReason(string json, string expected)
    {
        using StringContent body = new(json, System.Text.Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await Host.Client.PostAsync(Path("/api/settings/webhooks"), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expected, await ErrorOf(response));
        Assert.Empty(Webhooks.GetAll());
    }

    [Fact]
    public async Task Add_WhenTenExist_Returns409()
    {
        for (int index = 0; index < WebhookStore.MaxCount; index++)
        {
            _ = Webhooks.AddDiscord($"Hook {index}", OtherUrl);
        }

        using HttpResponseMessage response = await AddAsync("One more", Url);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("at most 10 integrations: delete one first", await ErrorOf(response));
    }

    [Fact]
    public async Task Delete_OfAStoredWebhook_Returns204AndRemovesIt()
    {
        Webhook added = Store(Url);

        using HttpResponseMessage response = await Host.Client.DeleteAsync(Path($"/api/settings/webhooks/{added.Id}"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(Webhooks.GetAll());
    }

    [Theory]
    [InlineData("DELETE", "/api/settings/webhooks/unknown")]
    [InlineData("POST", "/api/settings/webhooks/unknown/test")]
    public async Task UnknownId_Returns404(string method, string path)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), Path(path));

        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Test_PostsToThatWebhookOnlyAndReturns204()
    {
        Host.Http.Respond = _ => new HttpResponseMessage(HttpStatusCode.NoContent);
        Webhook added = Store(Url);
        _ = Store(OtherUrl);

        using HttpResponseMessage response = await Host.Client.PostAsync(Path($"/api/settings/webhooks/{added.Id}/test"), null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        RecordedRequest posted = Assert.Single(Host.Http.Requests);
        Assert.Equal(new Uri(Url), posted.Uri);
        Assert.Contains("Test notification", posted.Body, StringComparison.Ordinal);
        Assert.Empty(Feed.Page().Items);
    }

    [Fact]
    public async Task Test_WhenDiscordRefuses_Returns502WithoutTheUrl()
    {
        Webhook added = Store(Url);

        using HttpResponseMessage response = await Host.Client.PostAsync(Path($"/api/settings/webhooks/{added.Id}/test"), null);

        string body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("Discord did not accept the test message", body, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notifications_ListTheEventsSentToDiscordAndCountTheUnread()
    {
        Host.Services.GetRequiredService<PresenceManager>().NotifyAppStopping();

        JsonElement page = await JsonOf(await Host.Client.GetAsync(Path("/api/notifications")));

        JsonElement item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(
            (1, "Presence stopping", "warning", JsonValueKind.Null),
            (page.GetProperty("unread").GetInt32(),
                item.GetProperty("title").GetString(),
                item.GetProperty("level").GetString(),
                item.GetProperty("username").ValueKind));
    }

    [Fact]
    public async Task Notifications_MarkRead_Returns204AndLeavesOnlyLaterItemsUnread()
    {
        Feed.Add([new NotificationDraft("alice", "Seen", "Detail", NotificationFeed.Info)]);
        Feed.Add([new NotificationDraft("alice", "Not seen yet", "Detail", NotificationFeed.Info)]);

        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(
            Path("/api/notifications/read"), new { upTo = Feed.Page().Items.Single(item => item.Title == "Seen").Id });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, (await Host.Client.GetFromJsonAsync<JsonElement>(Path("/api/notifications"))).GetProperty("unread").GetInt32());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"upTo":-1}""")]
    public async Task Notifications_MarkReadWithoutAUsableId_Returns400(string json)
    {
        using StringContent body = new(json, System.Text.Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await Host.Client.PostAsync(Path("/api/notifications/read"), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("upTo must be the id of the newest notification seen", await ErrorOf(response));
    }

    [Fact]
    public async Task Add_WhenTheListCannotBeSaved_Returns500AndKeepsItEmpty()
    {
        string path = System.IO.Path.Combine(Host.DataDirectory, "webhooks.json");
        File.Delete(path);
        Directory.CreateDirectory(path);

        using HttpResponseMessage response = await AddAsync("Main", Url);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("could not save the integration list: check the data folder", await ErrorOf(response));
        Assert.Empty(Webhooks.GetAll());
    }

    private const string BotToken = "123456789:AAH-telegram-secret-token-abcdefgh";

    [Theory]
    [InlineData("""{"kind":"slack","name":"S","url":"https://hooks.slack.com/services/T/B0C1/slack-secret"}""", "slack", "hooks.slack.com/…/B0C1", "slack-secret")]
    [InlineData("""{"kind":"teams","name":"T","url":"https://prod-1.westus.logic.azure.com/workflows/x?sig=teams-secret"}""", "teams", "prod-1.westus.logic.azure.com", "teams-secret")]
    [InlineData("""{"kind":"telegram","name":"T","token":"123456789:AAH-telegram-secret-token-abcdefgh","chatId":" 42 "}""", "telegram", "chat 42", "telegram-secret")]
    [InlineData("""{"kind":"ntfy","name":"N","url":"https://ntfy.sh","topic":"ntfy-secret-topic","token":"tk_ntfy-secret"}""", "ntfy", "ntfy.sh/…pic", "ntfy-secret")]
    [InlineData("""{"kind":"gotify","name":"G","url":"http://gotify.lan","token":"gotify-secret"}""", "gotify", "gotify.lan", "gotify-secret")]
    [InlineData("""{"kind":"pushover","name":"P","token":"azGDORePK8gMaC0QOYAMyEEuzJnyUi","userKey":"uQiRzpo4DXghDmr9QzzfQu27cmVRsG"}""", "pushover", "user …VRsG", "azGDORePK8")]
    [InlineData("""{"kind":"generic","name":"W","url":"https://hooks.test/in/generic-secret"}""", "generic", "hooks.test", "generic-secret")]
    public async Task Add_OfEachKind_Returns201WithItsHintAndNoSecret(string json, string kind, string hint, string secret)
    {
        using HttpResponseMessage response = await PostJsonAsync("/api/settings/webhooks", json);

        string created = await response.Content.ReadAsStringAsync();
        string listed = await Host.Client.GetStringAsync(Path("/api/settings/webhooks"));
        JsonElement entry = JsonDocument.Parse(created).RootElement;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            (kind, hint, true, JsonValueKind.Null),
            (entry.GetProperty("kind").GetString(), entry.GetProperty("hint").GetString(), entry.GetProperty("enabled").GetBoolean(), entry.GetProperty("lastDelivery").ValueKind));
        Assert.All([created, listed], body => Assert.DoesNotContain(secret, body, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"kind":"slack","name":"S","url":"https://discord.com/api/webhooks/1/t"}""", SlackWebhook.UrlError)]
    [InlineData("""{"kind":"telegram","name":"T","token":"nope","chatId":"1"}""", TelegramWebhook.TokenError)]
    [InlineData("""{"kind":"telegram","name":"T","token":"123456789:AAH-telegram-secret-token-abcdefgh"}""", TelegramWebhook.ChatError)]
    [InlineData("""{"kind":"ntfy","name":"N","url":"https://ntfy.sh"}""", NtfyWebhook.TopicError)]
    [InlineData("""{"kind":"gotify","name":"G","url":"gotify.lan","token":"t"}""", GotifyWebhook.UrlError)]
    [InlineData("""{"kind":"pushover","name":"P","token":"a","userKey":"b"}""", PushoverWebhook.TokenError)]
    [InlineData("""{"kind":"generic","name":"W","url":"ftp://hooks.test/"}""", GenericWebhook.UrlError)]
    [InlineData("""{"kind":"generic","name":"","url":"https://hooks.test/"}""", WebhookStore.NameError)]
    public async Task Add_WithASettingInvalidForTheKind_Returns400WithTheReason(string json, string expected)
    {
        using HttpResponseMessage response = await PostJsonAsync("/api/settings/webhooks", json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expected, await ErrorOf(response));
        Assert.Empty(Webhooks.GetAll());
    }

    [Theory]
    [InlineData("""{"kind":"pigeon","name":"P","url":"https://hooks.test/"}""")]
    [InlineData("""{"kind":7,"name":"P","url":"https://hooks.test/"}""")]
    public async Task Add_OfAnUnknownKind_Returns400(string json)
    {
        using HttpResponseMessage response = await PostJsonAsync("/api/settings/webhooks", json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(Webhooks.GetAll());
    }

    [Fact]
    public async Task Add_OfASignedGenericWebhook_ShowsItsSigningSecretOnlyOnce()
    {
        using HttpResponseMessage response = await PostJsonAsync(
            "/api/settings/webhooks", """{"kind":"generic","name":"W","url":"https://hooks.test/in","signed":true}""");

        JsonElement entry = await JsonOf(response);
        string secret = entry.GetProperty("signingSecret").GetString() ?? string.Empty;
        string listed = await Host.Client.GetStringAsync(Path("/api/settings/webhooks"));
        Assert.Matches("^[0-9a-f]{64}$", secret);
        Assert.Equal("hooks.test · signed", entry.GetProperty("hint").GetString());
        Assert.DoesNotContain(secret, listed, StringComparison.Ordinal);
        Assert.DoesNotContain("signingSecret", listed, StringComparison.Ordinal);
        Assert.Equal(secret, Webhooks.Decrypt(Assert.Single(Webhooks.GetAll()))?.Settings.SigningSecret);
    }

    [Fact]
    public async Task Update_RenamesAndDisablesWithoutTouchingTheSettings()
    {
        Webhook added = Store(Url);

        using HttpResponseMessage response = await PutJsonAsync($"/api/settings/webhooks/{added.Id}", """{"name":" Renamed ","enabled":false}""");

        JsonElement entry = await JsonOf(response);
        Assert.Equal(("Renamed", false), (entry.GetProperty("name").GetString(), entry.GetProperty("enabled").GetBoolean()));
        Assert.Equal(Url, Webhooks.Decrypt(Assert.Single(Webhooks.GetAll()))?.Settings.Url);
        Assert.Empty(Webhooks.Targets());
    }

    [Fact]
    public async Task Update_WithANewUrl_Returns400AndKeepsTheStoredToken()
    {
        WebhookSettings stored = new(Url: "https://ntfy.sh", Topic: "presence-alerts", Token: "tk_ntfy-secret");
        Webhook added = Webhooks.Add(WebhookKind.Ntfy, "N", stored).Webhook ?? throw new InvalidOperationException("not added");

        using HttpResponseMessage response = await PutJsonAsync($"/api/settings/webhooks/{added.Id}", """{"url":"https://attacker.example","enabled":true}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(WebhookUpdateRequest.SettingsError, await ErrorOf(response));
        Assert.Equal(stored, Webhooks.Decrypt(Assert.Single(Webhooks.GetAll()))?.Settings);
    }

    [Theory]
    [InlineData("""{"name":"  "}""", WebhookStore.NameError)]
    [InlineData("""{"token":"987654321:AAH-replaced-secret-token-abcdefghi"}""", WebhookUpdateRequest.SettingsError)]
    public async Task Update_WithAnInvalidNameOrSetting_Returns400AndKeepsTheIntegration(string json, string expected)
    {
        Webhook added = Store(Url);

        using HttpResponseMessage response = await PutJsonAsync($"/api/settings/webhooks/{added.Id}", json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expected, await ErrorOf(response));
        Assert.Equal(added, Assert.Single(Webhooks.GetAll()));
    }

    [Fact]
    public async Task Update_OfAnUnknownId_Returns404()
    {
        using HttpResponseMessage response = await PutJsonAsync("/api/settings/webhooks/unknown", """{"enabled":false}""");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Test_WhenTheServiceRefuses_Returns502NamingItAndListsTheFailedStatus()
    {
        Host.Http.Respond = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        Webhook added = Webhooks.Add(WebhookKind.Telegram, "Phone", new WebhookSettings(Token: BotToken, ChatId: "42")).Webhook
            ?? throw new InvalidOperationException("not added");

        using HttpResponseMessage response = await Host.Client.PostAsync(Path($"/api/settings/webhooks/{added.Id}/test"), null);

        string body = await response.Content.ReadAsStringAsync();
        JsonElement status = (await Host.Client.GetFromJsonAsync<JsonElement>(Path("/api/settings/webhooks")))[0].GetProperty("lastDelivery");
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("Telegram did not accept the test message (HTTP 401): check the settings", await ErrorOf(response));
        Assert.DoesNotContain("telegram-secret", body, StringComparison.Ordinal);
        Assert.Equal((false, "HTTP 401"), (status.GetProperty("ok").GetBoolean(), status.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Test_OfAnIntegrationItCannotDecrypt_Returns502()
    {
        await File.WriteAllTextAsync(
            System.IO.Path.Combine(Host.DataDirectory, "webhooks.json"),
            """[{"id":"a","kind":"slack","name":"S","hint":"h","secret":"{ not json","createdAt":"2026-12-01T12:00:00Z"}]""");
        Webhooks.Reload();

        using HttpResponseMessage response = await Host.Client.PostAsync(Path("/api/settings/webhooks/a/test"), null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("S cannot be decrypted with the secrets key: add it again", await ErrorOf(response));
    }

    private async Task<HttpResponseMessage> PostJsonAsync(string path, string json)
    {
        using StringContent body = new(json, System.Text.Encoding.UTF8, "application/json");
        return await Host.Client.PostAsync(Path(path), body);
    }

    private async Task<HttpResponseMessage> PutJsonAsync(string path, string json)
    {
        using StringContent body = new(json, System.Text.Encoding.UTF8, "application/json");
        return await Host.Client.PutAsync(Path(path), body);
    }

    private WebhookStore Webhooks => Host.Services.GetRequiredService<WebhookStore>();

    private NotificationFeed Feed => Host.Services.GetRequiredService<NotificationFeed>();

    private Webhook Store(string url) => Webhooks.AddDiscord("Hook", url).Webhook ?? throw new InvalidOperationException("not added");

    private Task<HttpResponseMessage> AddAsync(string name, string url) =>
        Host.Client.PostAsJsonAsync(Path("/api/settings/webhooks"), new { name, url });
}
