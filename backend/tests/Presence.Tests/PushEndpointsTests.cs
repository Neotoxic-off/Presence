using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Users;
using Xunit;

namespace Presence.Tests;

/// <summary>Phone notifications over HTTP: every role, own devices only, never a device's credentials back.</summary>
public sealed class PushEndpointsTests : ApiTest
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/device-token";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Host.Accounts.Upsert(new AccountRecord { Username = "alice" });
        Host.Http.Respond = _ => new HttpResponseMessage(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Key_ReturnsThePublicKey()
    {
        using HttpResponseMessage response = await Host.ClientFor(Role.Visitor, "alice").GetAsync(Uri("/api/push/key"));
        JsonElement body = await JsonOf(response);

        Assert.Equal(Host.Services.GetRequiredService<VapidKeys>().PublicKey, body.GetProperty("publicKey").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [Fact]
    public async Task Subscribe_AsAVisitor_ListsTheDeviceWithoutItsCredentials()
    {
        HttpClient visitor = Host.ClientFor(Role.Visitor, "alice");

        using HttpResponseMessage response = await SubscribeAsync(visitor, Endpoint);
        using HttpResponseMessage list = await visitor.GetAsync(Uri("/api/push/subscriptions"));
        JsonElement listed = (await JsonOf(list)).EnumerateArray().Single();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((await JsonOf(response)).GetProperty("id").GetString(), listed.GetProperty("id").GetString());
        Assert.Equal("fcm.googleapis.com", listed.GetProperty("service").GetString());
        Assert.Equal("important", listed.GetProperty("preset").GetString());
        Assert.Equal(["id", "service", "createdAt", "preset"], listed.EnumerateObject().Select(property => property.Name));
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/x", true, PushSubscriptionRules.EndpointError)]
    [InlineData("https://169.254.169.254/latest", true, PushSubscriptionRules.EndpointError)]
    [InlineData(Endpoint, false, PushSubscriptionRules.KeysError)]
    public async Task Subscribe_WithAnUnsafeEndpointOrBadKeys_Returns400(string endpoint, bool realKeys, string error)
    {
        (string p256dh, string auth) = PushSubscriptionStoreTests.NewKeys();

        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(
            Uri("/api/push/subscriptions"),
            new { endpoint, keys = new { p256dh = realKeys ? p256dh : auth, auth } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, await ErrorOf(response));
        Assert.Empty(Host.Services.GetRequiredService<PushSubscriptionStore>().GetAll());
    }

    [Fact]
    public async Task Subscribe_WithoutKeys_Returns400()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Uri("/api/push/subscriptions"), new { endpoint = Endpoint });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("endpoint, keys.p256dh and keys.auth are required", await ErrorOf(response));
    }

    [Fact]
    public async Task Subscribe_PastTheCap_Returns409()
    {
        for (int index = 0; index < PushSubscriptionStore.MaxPerUser; index++)
        {
            using HttpResponseMessage added = await SubscribeAsync(Host.Client, $"{Endpoint}-{index}");
        }

        using HttpResponseMessage response = await SubscribeAsync(Host.Client, $"{Endpoint}-new");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("at most 10 devices per user: remove one first", await ErrorOf(response));
    }

    [Fact]
    public async Task SetPreset_OnOwnDevice_ReturnsTheNewPreset()
    {
        string id = await SubscribedIdAsync(Host.Client);

        using HttpResponseMessage response = await Host.Client.PutAsJsonAsync(Uri($"/api/push/subscriptions/{id}"), new { preset = "everything" });

        Assert.Equal("everything", (await JsonOf(response)).GetProperty("preset").GetString());
    }

    [Fact]
    public async Task SetPreset_WithoutAPreset_Returns400()
    {
        string id = await SubscribedIdAsync(Host.Client);

        using HttpResponseMessage response = await Host.Client.PutAsJsonAsync(Uri($"/api/push/subscriptions/{id}"), new { });

        Assert.Equal("preset must be important, everything or off", await ErrorOf(response));
    }

    [Fact]
    public async Task AnotherUsersDevice_CannotBeChangedRemovedOrTested()
    {
        string id = await SubscribedIdAsync(Host.ClientFor(Role.Visitor, "alice"));
        HttpClient other = Host.ClientFor(Role.Operator);

        using HttpResponseMessage preset = await other.PutAsJsonAsync(Uri($"/api/push/subscriptions/{id}"), new { preset = "off" });
        using HttpResponseMessage removed = await other.DeleteAsync(Uri($"/api/push/subscriptions/{id}"));
        using HttpResponseMessage tested = await other.PostAsJsonAsync(Uri("/api/push/test"), new { id });

        Assert.Equal(
            [HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound],
            [preset.StatusCode, removed.StatusCode, tested.StatusCode]);
        Assert.Empty(Host.Http.Requests);
        Assert.Single(Host.Services.GetRequiredService<PushSubscriptionStore>().GetAll());
    }

    [Fact]
    public async Task Remove_OwnDevice_Returns204()
    {
        string id = await SubscribedIdAsync(Host.Client);

        using HttpResponseMessage response = await Host.Client.DeleteAsync(Uri($"/api/push/subscriptions/{id}"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(Host.Services.GetRequiredService<PushSubscriptionStore>().GetAll());
    }

    [Fact]
    public async Task Test_PostsToTheDevicesPushService()
    {
        string id = await SubscribedIdAsync(Host.Client);

        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Uri("/api/push/test"), new { id });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(new Uri(Endpoint), Assert.Single(Host.Http.Requests).Uri);
    }

    [Theory]
    [InlineData(HttpStatusCode.Gone, HttpStatusCode.NotFound, "this device is no longer subscribed: turn notifications on again")]
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.BadGateway, "the push service did not take the test: try again later")]
    public async Task Test_WhenThePushServiceRefuses_SaysWhy(HttpStatusCode answer, HttpStatusCode status, string error)
    {
        string id = await SubscribedIdAsync(Host.Client);
        Host.Http.Respond = _ => new HttpResponseMessage(answer);

        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Uri("/api/push/test"), new { id });

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(error, await ErrorOf(response));
    }

    [Fact]
    public async Task DeletingAUser_RemovesTheirDevices()
    {
        await SubscribedIdAsync(Host.ClientFor(Role.Visitor, "alice"));
        UserRecord visitor = Host.Users.GetAll().Single(user => user.Role == Role.Visitor);

        using HttpResponseMessage response = await Host.Client.DeleteAsync(Uri($"/api/users/{visitor.Id}"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(Host.Services.GetRequiredService<PushSubscriptionStore>().GetAll());
    }

    [Fact]
    public async Task ResettingAUsersPassword_RemovesTheirDevices()
    {
        await SubscribedIdAsync(Host.ClientFor(Role.Visitor, "alice"));
        UserRecord visitor = Host.Users.GetAll().Single(user => user.Role == Role.Visitor);

        using HttpResponseMessage response = await Host.Client.PostAsync(Uri($"/api/users/{visitor.Id}/reset-password"), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(Host.Services.GetRequiredService<PushSubscriptionStore>().GetAll());
    }

    [Fact]
    public async Task Backup_LeavesOutThePushKeysAndDevices()
    {
        await SubscribedIdAsync(Host.Client);

        using ZipArchive archive = new(new MemoryStream(await Host.Client.GetByteArrayAsync(Uri("/api/backup"))));

        Assert.True(File.Exists(Path.Combine(Host.DataDirectory, "vapid.json")));
        Assert.True(File.Exists(Path.Combine(Host.DataDirectory, "push-subscriptions.json")));
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName is "vapid.json" or "push-subscriptions.json");
    }

    private static async Task<HttpResponseMessage> SubscribeAsync(HttpClient client, string endpoint)
    {
        (string p256dh, string auth) = PushSubscriptionStoreTests.NewKeys();
        return await client.PostAsJsonAsync(Uri("/api/push/subscriptions"), new { endpoint, keys = new { p256dh, auth } });
    }

    private static async Task<string> SubscribedIdAsync(HttpClient client)
    {
        using HttpResponseMessage response = await SubscribeAsync(client, Endpoint);
        return (await JsonOf(response)).GetProperty("id").GetString() ?? throw new InvalidOperationException("no id");
    }

    private static Uri Uri(string path) => new(path, UriKind.Relative);
}
