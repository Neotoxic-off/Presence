using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Api;
using Presence.Steam.Progress;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The level, privacy, discovery-queue and player-count routes on a real host,
/// with the live Steam session replaced by <see cref="FakeProgressAccount"/>.
/// </summary>
public sealed class ProgressEndpointsTests : IAsyncLifetime
{
    private readonly FakeProgressAccounts _accounts = new();
    private readonly FakeProgressAccount _alice = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public static TheoryData<string, string> LiveRoutes => new()
    {
        { "GET", "progress" },
        { "GET", "privacy" },
        { "POST", "discovery-queue/clear" },
    };

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync(replaceServices: services =>
        {
            services.AddSingleton<IProgressAccounts>(_accounts);
            services.AddSingleton<TimeProvider>(new InstantClock());
        });
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 730 });
        _accounts.Live["alice"] = _alice;
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    [Theory]
    [MemberData(nameof(LiveRoutes))]
    [InlineData("GET", "discovery-queue")]
    public async Task Route_UnknownAccount_Returns404(string method, string path)
    {
        using HttpResponseMessage response = await SendAsync(method, $"/api/accounts/nobody/{path}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(LiveRoutes))]
    public async Task Route_StoppedAccount_Returns409NotRunning(string method, string path)
    {
        using HttpResponseMessage response = await SendAsync(method, $"/api/accounts/bob/{path}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bob is not running", (await JsonOf(response)).GetProperty("error").GetString());
    }

    [Theory]
    [MemberData(nameof(LiveRoutes))]
    public async Task Route_SteamSilent_Returns502(string method, string path)
    {
        _alice.PlayerLevel = null;

        using HttpResponseMessage response = await SendAsync(method, $"/api/accounts/alice/{path}");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.StartsWith("Steam did not answer", (await JsonOf(response)).GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Progress_ReturnsTheLevelReport()
    {
        _alice.BadgePages[1] = "<div class=\"profile_xp_block_xp\">XP 1,550</div>";

        using HttpResponseMessage response = await SendAsync("GET", "/api/accounts/alice/progress");

        JsonElement body = await JsonOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(12, body.GetProperty("level").GetInt32());
        Assert.Equal(1550, body.GetProperty("xp").GetInt64());
        Assert.Equal(50, body.GetProperty("xpToNextLevel").GetInt64());
        Assert.Equal(0, body.GetProperty("cardSets").GetProperty("complete").GetInt32());
    }

    [Fact]
    public async Task Privacy_ReturnsStatesAndWarnings()
    {
        _alice.Privacy = new CPrivacySettings { privacy_state = 3, privacy_state_inventory = 1, privacy_state_ownedgames = 3 };

        using HttpResponseMessage response = await SendAsync("GET", "/api/accounts/alice/privacy");

        JsonElement body = await JsonOf(response);
        Assert.Equal("private", body.GetProperty("inventory").GetString());
        Assert.Equal("Public inventory", body.GetProperty("warnings")[0].GetProperty("feature").GetString());
        Assert.Equal(PrivacyAudit.SettingsUrl, body.GetProperty("settingsUrl").GetString());
    }

    [Fact]
    public async Task DiscoveryQueue_OffByDefault_ToggleWorksOnAStoppedAccount()
    {
        using HttpResponseMessage before = await SendAsync("GET", "/api/accounts/bob/discovery-queue");
        using HttpResponseMessage toggled = await Host.Client.PutAsJsonAsync(
            new Uri("/api/accounts/bob/discovery-queue", UriKind.Relative), new DiscoveryToggle(true));

        Assert.False((await JsonOf(before)).GetProperty("enabled").GetBoolean());
        Assert.True((await JsonOf(toggled)).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task DiscoveryQueue_ToggleUnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.PutAsJsonAsync(
            new Uri("/api/accounts/nobody/discovery-queue", UriKind.Relative), new DiscoveryToggle(true));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DiscoveryQueue_Clear_ReturnsWhatItDid()
    {
        _alice.DiscoveryQueues.Enqueue(FakeProgressAccount.Queue(1, 2));

        using HttpResponseMessage response = await SendAsync("POST", "/api/accounts/alice/discovery-queue/clear");
        using HttpResponseMessage state = await SendAsync("GET", "/api/accounts/alice/discovery-queue");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await JsonOf(response)).GetProperty("skipped").GetInt32());
        Assert.Equal(1, (await JsonOf(state)).GetProperty("lastRun").GetProperty("queues").GetInt32());
    }

    [Fact]
    public async Task DiscoveryQueue_ClearWhileClearing_Returns409()
    {
        _alice.DiscoveryGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<HttpResponseMessage> first = SendAsync("POST", "/api/accounts/alice/discovery-queue/clear");
        await _alice.DiscoveryAsked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using HttpResponseMessage second = await SendAsync("POST", "/api/accounts/alice/discovery-queue/clear");
        _alice.DiscoveryGate.SetResult();
        using HttpResponseMessage firstResponse = await first;

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("this account's queue is already being cleared", (await JsonOf(second)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task PlayerCounts_ReturnsCountsByAppId()
    {
        _alice.Players[730] = 1_234;

        using HttpResponseMessage response = await SendAsync("GET", "/api/player-counts?appids=730,570");

        JsonElement counts = (await JsonOf(response)).GetProperty("counts");
        Assert.Equal(1_234, counts.GetProperty("730").GetInt32());
        Assert.False(counts.TryGetProperty("570", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?appids=")]
    [InlineData("?appids=abc")]
    [InlineData("?appids=0")]
    [InlineData("?appids=-1")]
    public async Task PlayerCounts_BadAppIds_Returns400(string query)
    {
        using HttpResponseMessage response = await SendAsync("GET", $"/api/player-counts{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void ParseAppIds_OverOneBatch_IsRejected()
    {
        string tooMany = string.Join(',', Enumerable.Range(1, PlayerCounts.MaxBatch + 1));

        Assert.Null(ProgressEndpoints.ParseAppIds(tooMany));
        Assert.Equal([1u, 2u], ProgressEndpoints.ParseAppIds(" 1 , 2 "));
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string path)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative));
        return await Host.Client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();
}
