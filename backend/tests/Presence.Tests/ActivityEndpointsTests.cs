using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Api;
using Presence.Steam.Activity;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The key and pending-items routes on a real host, with the live Steam
/// session replaced by <see cref="FakeAccountActivity"/>.
/// </summary>
public sealed class ActivityEndpointsTests : IAsyncLifetime
{
    private const string Key = "AAAAA-BBBBB-CCCCC";

    private readonly FakeAccountActivities _accounts = new();
    private readonly FakeAccountActivity _alice = new();
    private readonly ManualClock _clock = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync(new StubHttp(), services => services
            .AddSingleton<IAccountActivities>(_accounts)
            .AddSingleton(new KeyRedeemer(_clock)));
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 730 });
        _accounts.Live["alice"] = _alice;
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    private Task<HttpResponseMessage> RedeemAsync(string username, string? keys) =>
        Host.Client.PostAsJsonAsync(new Uri($"/api/accounts/{username}/keys", UriKind.Relative), new { keys });

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Keys_UnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await RedeemAsync("nobody", Key);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Keys_StoppedAccount_Returns409NotRunning()
    {
        using HttpResponseMessage response = await RedeemAsync("bob", Key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bob is not running", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(null, "paste at least one key")]
    [InlineData("AAAAA-BBBBB-CCCCC not-a-key-12345", "not a Steam key: **********12345")]
    public async Task Keys_InvalidPaste_Returns400WithoutSendingAnything(string? keys, string error)
    {
        using HttpResponseMessage response = await RedeemAsync("alice", keys);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, (await JsonOf(response)).GetProperty("error").GetString());
        Assert.Empty(_alice.SentKeys);
    }

    [Fact]
    public async Task Keys_ValidPaste_ReturnsAMaskedResultPerKey()
    {
        _alice.Replies.Enqueue(FakeAccountActivity.Activated("Portal 2"));
        _alice.Replies.Enqueue(FakeAccountActivity.Failed(EPurchaseResultDetail.AlreadyPurchased));

        using HttpResponseMessage response = await RedeemAsync("alice", "aaaaa-bbbbb-ccccc\nAAAAA-BBBBB-DDDDD");
        JsonElement body = await JsonOf(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("done", body.GetProperty("status").GetString());
        JsonElement first = body.GetProperty("results")[0];
        Assert.Equal("************CCCCC", first.GetProperty("key").GetString());
        Assert.Equal("activated", first.GetProperty("outcome").GetString());
        Assert.Equal("Portal 2", first.GetProperty("items")[0].GetString());
        Assert.Equal("owned", body.GetProperty("results")[1].GetProperty("outcome").GetString());
        Assert.Equal([Key, "AAAAA-BBBBB-DDDDD"], _alice.SentKeys);
        Assert.DoesNotContain(Key, body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keys_WhileKeysAreBeingActivated_Returns409Busy()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _alice.Gate = () =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        Task<HttpResponseMessage> first = RedeemAsync("alice", Key);
        await entered.Task;

        using HttpResponseMessage response = await RedeemAsync("alice", Key);
        release.SetResult();
        (await first).Dispose();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("keys are already being activated on this account", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Keys_DuringTheCooldown_Returns429WithItsEnd()
    {
        _alice.Replies.Enqueue(FakeAccountActivity.Failed(EPurchaseResultDetail.RateLimited));
        (await RedeemAsync("alice", Key)).Dispose();

        using HttpResponseMessage response = await RedeemAsync("alice", Key);
        JsonElement body = await JsonOf(response);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("too many failed keys: try again after 13:00 UTC", body.GetProperty("error").GetString());
        Assert.Equal(_clock.Now + KeyRedeemer.Cooldown, body.GetProperty("cooldownUntil").GetDateTimeOffset());
    }

    [Fact]
    public async Task Pending_ListsTheCountsOfTheAccountsThatAnswer()
    {
        _alice.Pending = new PendingCounts(1, 2, 0, 0, 3, 4);
        _accounts.Live["bob"] = new FakeAccountActivity("bob");

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/activity/pending", UriKind.Relative));
        JsonElement body = await JsonOf(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement only = Assert.Single(body.EnumerateArray());
        Assert.Equal("alice", only.GetProperty("username").GetString());
        Assert.Equal(2, only.GetProperty("pending").GetProperty("friendInvites").GetInt32());
        Assert.Equal([ActivityEndpoints.PendingMaxAge], _alice.PendingReads);
    }

    [Fact]
    public async Task UpdateAccount_IncludeMessageText_IsStoredAndShown()
    {
        using HttpResponseMessage response = await Host.Client.PutAsJsonAsync(
            new Uri("/api/accounts/alice", UriKind.Relative),
            new { includeMessageText = true });

        Assert.True((await JsonOf(response)).GetProperty("includeMessageText").GetBoolean());
        Assert.True(Host.Accounts.Find("alice")?.IncludeMessageText);
    }
}
