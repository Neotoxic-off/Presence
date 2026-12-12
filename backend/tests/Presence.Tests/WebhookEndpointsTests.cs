using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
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
            ["createdAt", "hint", "id", "name"],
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
    [InlineData("""{"name":"Main"}""", WebhookStore.UrlError)]
    [InlineData("""{"name":"Main","url":"http://127.0.0.1/api/webhooks/1/t"}""", WebhookStore.UrlError)]
    [InlineData("""{"name":"Main","url":"https://discord.com.evil.example/api/webhooks/1/t"}""", WebhookStore.UrlError)]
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
            _ = Webhooks.Add($"Hook {index}", OtherUrl);
        }

        using HttpResponseMessage response = await AddAsync("One more", Url);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("at most 10 webhooks: delete one first", await ErrorOf(response));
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

        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Path("/api/notifications/read"), new { upTo = 1 });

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
        Assert.Equal("could not save the webhook list: check the data folder", await ErrorOf(response));
        Assert.Empty(Webhooks.GetAll());
    }

    private WebhookStore Webhooks => Host.Services.GetRequiredService<WebhookStore>();

    private NotificationFeed Feed => Host.Services.GetRequiredService<NotificationFeed>();

    private Webhook Store(string url) => Webhooks.Add("Hook", url).Webhook ?? throw new InvalidOperationException("not added");

    private Task<HttpResponseMessage> AddAsync(string name, string url) =>
        Host.Client.PostAsJsonAsync(Path("/api/settings/webhooks"), new { name, url });
}
