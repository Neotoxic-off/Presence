using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Api;
using Presence.Steam;
using Presence.Steam.Insights;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The account API on a real Kestrel host: every validation error, the
/// partial-update rules and the commands that only need a stopped account.
/// No test starts a worker, so nothing reaches Steam.
/// </summary>
public sealed class AccountEndpointsTests : ApiTest
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Host.Accounts.Upsert(new AccountRecord
        {
            Username = "alice",
            AppId = 730,
            ExtraAppIds = [570],
            GameName = "CS2",
            AutoStart = false,
            HumanizeHoursPerDay = 3,
            Profile = BehaviorProfile.Human,
            RichPresence = new Dictionary<string, string> { ["status"] = "idle" },
            GoalHours = 10,
            GoalHoursByApp = new Dictionary<uint, double> { [730] = 10, [570] = 5 },
        });
    }

    [Theory]
    [InlineData("/api/accounts", """{"username":"bob","password":"hunter2"}""")]
    [InlineData("/api/accounts/import", "[]")]
    public async Task PasswordCreationAndImport_AreGone_Return405(string path, string json)
    {
        using StringContent body = new(json, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri(path, UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal("alice", Assert.Single(Host.Accounts.GetAll()).Username);
    }

    [Fact]
    public async Task List_ReturnsEveryAccountWithFlagsInsteadOfSecrets()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts", UriKind.RelativeOrAbsolute));

        string body = await response.Content.ReadAsStringAsync();
        JsonElement alice = JsonDocument.Parse(body).RootElement[0];
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            ("alice", "Human", "Stopped", "missing", "CS2", "auto"),
            (alice.GetProperty("username").GetString(),
                alice.GetProperty("profile").GetString(),
                alice.GetProperty("status").GetString(),
                alice.GetProperty("tokenState").GetString(),
                alice.GetProperty("gameName").GetString(),
                alice.GetProperty("onlineStatus").GetString()));
        Assert.False(alice.TryGetProperty("hasPassword", out _));
        Assert.False(alice.TryGetProperty("hasSharedSecret", out _));
        Assert.False(alice.TryGetProperty("hasDiscordWebhook", out _));
        Assert.DoesNotContain("webhooks", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_UnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await UpdateAsync("nobody", "{}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("{}", 730u, new uint[] { 570 }, "CS2")]
    [InlineData("""{"appId":0}""", 570u, new uint[0], null)]
    [InlineData("""{"appId":0,"extraAppIds":[]}""", 0u, new uint[0], null)]
    [InlineData("""{"appId":440}""", 440u, new uint[] { 570 }, null)]
    [InlineData("""{"appId":440,"gameName":" TF2 "}""", 440u, new uint[] { 570 }, "TF2")]
    [InlineData("""{"appId":570}""", 570u, new uint[0], null)]
    [InlineData("""{"extraAppIds":[730,620,620,0]}""", 730u, new uint[] { 620 }, "CS2")]
    public async Task Update_MovesTheAnnouncedGamesAndKeepsTheNameOnlyForTheSameApp(
        string json, uint expectedAppId, uint[] expectedExtras, string? expectedName)
    {
        using HttpResponseMessage response = await UpdateAsync("alice", json);

        AccountRecord stored = Stored("alice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedAppId, stored.AppId);
        Assert.Equal(expectedExtras, stored.ExtraAppIds);
        Assert.Equal(expectedName, stored.GameName);
    }

    [Theory]
    [InlineData("{}", nameof(OnlineStatus.Away))]
    [InlineData("""{"onlineStatus":"auto"}""", nameof(OnlineStatus.Auto))]
    [InlineData("""{"onlineStatus":"online"}""", nameof(OnlineStatus.Online))]
    [InlineData("""{"onlineStatus":" Invisible "}""", nameof(OnlineStatus.Invisible))]
    [InlineData("""{"onlineStatus":"OFFLINE"}""", nameof(OnlineStatus.Offline))]
    public async Task Update_OnlineStatus_AbsentKeepsSentReplaces(string json, string expected)
    {
        Host.Accounts.Upsert(Stored("alice") with { OnlineStatus = OnlineStatus.Away });

        using HttpResponseMessage response = await UpdateAsync("alice", json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Stored("alice").OnlineStatus.ToString());
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("Away,Online")]
    public async Task Update_WithAnUnknownOnlineStatus_Returns400AndKeepsTheStoredOne(string status)
    {
        using StringContent body = new(JsonSerializer.Serialize(new { onlineStatus = status }), Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await Host.Client.PutAsync(new Uri("/api/accounts/alice", UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AccountEndpoints.OnlineStatusError, await ErrorOf(response));
        Assert.Equal(OnlineStatus.Auto, Stored("alice").OnlineStatus);
    }

    [Fact]
    public async Task Update_ReturnsTheOnlineStatusAsALowercaseName()
    {
        using HttpResponseMessage response = await UpdateAsync("alice", """{"onlineStatus":"invisible"}""");

        Assert.Equal("invisible", (await JsonOf(response)).GetProperty("onlineStatus").GetString());
    }

    [Theory]
    [InlineData("human", nameof(BehaviorProfile.Human))]
    [InlineData("SHARED", nameof(BehaviorProfile.Shared))]
    [InlineData(" Nerd ", nameof(BehaviorProfile.Nerd))]
    [InlineData("bogus", nameof(BehaviorProfile.Human))]
    [InlineData("1", nameof(BehaviorProfile.Human))]
    [InlineData("7", nameof(BehaviorProfile.Human))]
    [InlineData("Human,Nerd", nameof(BehaviorProfile.Human))]
    public async Task Update_AcceptsAProfileByItsNameOnly(string profile, string expected)
    {
        using StringContent body = new(JsonSerializer.Serialize(new { profile }), Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await Host.Client.PutAsync(new Uri("/api/accounts/alice", UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Stored("alice").Profile.ToString());
    }

    [Fact]
    public async Task Update_CapsExtraAppIdsAtThirty()
    {
        uint[] extras = Enumerable.Range(1, 40).Select(id => (uint)id).ToArray();

        using HttpResponseMessage response = await Host.Client.PutAsJsonAsync("/api/accounts/alice", new { extraAppIds = extras });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(extras.Take(30), Stored("alice").ExtraAppIds);
    }

    [Theory]
    [InlineData("{}", 3, nameof(BehaviorProfile.Human), true)]
    [InlineData("""{"humanizeHours":30,"profile":"shared","autoStart":true}""", 20, nameof(BehaviorProfile.Shared), true)]
    [InlineData("""{"humanizeHours":-1,"profile":"bogus","autoStart":false}""", 0, nameof(BehaviorProfile.Human), false)]
    public async Task Update_ClampsHumanizeAndIgnoresAnUnknownProfile(
        string json, double expectedHours, string expectedProfile, bool expectedAutoStart)
    {
        Host.Accounts.Upsert(Stored("alice") with { AutoStart = true });

        using HttpResponseMessage response = await UpdateAsync("alice", json);

        AccountRecord stored = Stored("alice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((expectedHours, expectedProfile, expectedAutoStart), (stored.HumanizeHoursPerDay, stored.Profile.ToString(), stored.AutoStart));
    }

    [Theory]
    [InlineData("{}", "status", "idle")]
    [InlineData("""{"richPresence":{"steam_display":" #Menu "}}""", "steam_display", "#Menu")]
    public async Task Update_RichPresence_AbsentKeepsSentReplaces(string json, string key, string value)
    {
        using HttpResponseMessage response = await UpdateAsync("alice", json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new Dictionary<string, string> { [key] = value }, Host.Accounts.Find("alice")?.RichPresence);
    }

    [Fact]
    public async Task Update_WithOnlyBlankRichPresence_ClearsIt()
    {
        using HttpResponseMessage response = await UpdateAsync("alice", """{"richPresence":{"a":" "}}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Host.Accounts.Find("alice")?.RichPresence);
    }

    [Fact]
    public async Task Update_WithoutAGoalMap_KeepsTheStoredGoals()
    {
        using HttpResponseMessage response = await UpdateAsync("alice", "{}");

        AccountRecord stored = Stored("alice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((10.0, 10.0, 5.0), (stored.GoalHours, stored.GoalFor(730), stored.GoalFor(570)));
    }

    [Fact]
    public async Task Update_WithAGoalMap_ReplacesTheGoals()
    {
        using HttpResponseMessage response = await UpdateAsync("alice", """{"goalHoursByApp":{"570":8}}""");

        AccountRecord stored = Stored("alice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((0.0, 0.0, 8.0), (stored.GoalHours, stored.GoalFor(730), stored.GoalFor(570)));
    }

    [Fact]
    public async Task Update_ReturnsTheUpdatedAccount()
    {
        using HttpResponseMessage response = await UpdateAsync("alice", """{"appId":440}""");

        JsonElement body = await JsonOf(response);
        Assert.Equal(("alice", 440u), (body.GetProperty("username").GetString(), body.GetProperty("appId").GetUInt32()));
    }

    [Fact]
    public async Task Delete_UnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.DeleteAsync(new Uri("/api/accounts/nobody", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Delete_RemovesTheAccountAndItsRefreshToken()
    {
        string tokens = Directory.CreateDirectory(Path.Combine(Host.DataDirectory, "tokens")).FullName;
        string token = Path.Combine(tokens, "alice.token");
        await File.WriteAllTextAsync(token, "refresh");

        using HttpResponseMessage response = await Host.Client.DeleteAsync(new Uri("/api/accounts/alice", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(Host.Accounts.Find("alice"));
        Assert.False(File.Exists(token));
    }

    [Fact]
    public async Task Delete_ForgetsTheSignInDetailChangeTimes()
    {
        PerAccountStore<CredentialTimes> credentials = Host.Services.GetRequiredService<PerAccountStore<CredentialTimes>>();
        await credentials.UpdateAsync("alice", _ => new CredentialTimes(1_600_000_000, 0, 0));

        using HttpResponseMessage response = await Host.Client.DeleteAsync(new Uri("/api/accounts/alice", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(credentials.Get("alice"));
    }

    [Fact]
    public async Task Start_UnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/accounts/nobody/start", UriKind.RelativeOrAbsolute), null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Start_WithoutAGame_Returns400()
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AutoStart = false });

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/accounts/bob/start", UriKind.RelativeOrAbsolute), null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("no game configured — pick one from the catalog first", await ErrorOf(response));
    }

    [Theory]
    [InlineData("alice", "stop")]
    [InlineData("alice", "pause")]
    [InlineData("alice", "resume")]
    [InlineData("nobody", "stop")]
    [InlineData("nobody", "pause")]
    [InlineData("nobody", "resume")]
    public async Task Command_WithoutARunningWorker_Returns404(string username, string command)
    {
        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri($"/api/accounts/{username}/{command}", UriKind.RelativeOrAbsolute), null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Achievements_UnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts/nobody/achievements", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Achievements_OfAStoppedAccount_AreNotReady()
    {
        Host.Accounts.Upsert(Stored("alice") with { PinnedAchievement = "ACH_WIN" });

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts/alice/achievements", UriKind.RelativeOrAbsolute));

        JsonElement body = await JsonOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            (false, false, "ACH_WIN", 0),
            (body.GetProperty("ready").GetBoolean(),
                body.GetProperty("connected").GetBoolean(),
                body.GetProperty("pinnedAchievement").GetString(),
                body.GetProperty("achievements").GetArrayLength()));
    }

    [Fact]
    public async Task Pin_UnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/accounts/nobody/pin", new { apiName = "A" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(" ACH_WIN ", "ACH_WIN")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task Pin_SetsOrClearsThePinnedAchievement(string? apiName, string? expected)
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/accounts/alice/pin", new { apiName });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("alice")?.PinnedAchievement);
    }

    [Fact]
    public async Task Licenses_UnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync("/api/accounts/nobody/licenses", new { });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"appIds":[]}""")]
    [InlineData("""{"appIds":[10,10,0]}""")]
    public async Task Licenses_OnAStoppedAccount_Returns400(string json)
    {
        using StringContent body = new(json, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/accounts/alice/licenses", UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Account is not running — start it first", await ErrorOf(response));
    }

    [Fact]
    public async Task Licenses_OfAnAppTheOwnerRemoved_RequestsNothingAndSpendsNoBudget()
    {
        Host.Services.GetRequiredService<StoreLedger>().MarkRemoved("alice", [10]);

        using HttpResponseMessage response = await PostLicensesAsync("""{"appIds":[10]}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Nothing to claim: no app id, or the owner removed these licenses", await ErrorOf(response));
        Assert.Equal(LicenseBudget.PerHour, Host.Services.GetRequiredService<LicenseBudget>().Remaining("alice"));
    }

    [Fact]
    public async Task Licenses_OnAStoppedAccount_KeepsTheHourlyBudget()
    {
        using HttpResponseMessage response = await PostLicensesAsync("""{"appIds":[10,20]}""");

        Assert.Equal("Account is not running — start it first", await ErrorOf(response));
        Assert.Equal(LicenseBudget.PerHour, Host.Services.GetRequiredService<LicenseBudget>().Remaining("alice"));
    }

    private async Task<HttpResponseMessage> PostLicensesAsync(string json)
    {
        using StringContent body = new(json, Encoding.UTF8, "application/json");
        return await Host.Client.PostAsync(new Uri("/api/accounts/alice/licenses", UriKind.RelativeOrAbsolute), body);
    }

    [Theory]
    [InlineData("/api/events")]
    [InlineData("/api/events?limit=5")]
    public async Task Events_ReturnsTheActivityLog(string path)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri(path, UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Array, (await JsonOf(response)).ValueKind);
    }

    [Fact]
    public async Task Stream_SendsTheAccountListAtOnce()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(
            new Uri("/api/accounts/stream", UriKind.RelativeOrAbsolute), HttpCompletionOption.ResponseHeadersRead);
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync());

        string? first = await reader.ReadLineAsync();

        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("data: [", first, StringComparison.Ordinal);
        Assert.Contains("\"username\":\"alice\"", first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stream_SendsTheListAgainWhenAnAccountChanges()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(
            new Uri("/api/accounts/stream", UriKind.RelativeOrAbsolute), HttpCompletionOption.ResponseHeadersRead);
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync());
        await reader.ReadLineAsync();
        await reader.ReadLineAsync();

        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AutoStart = false });
        string? next = await reader.ReadLineAsync();

        Assert.Contains("\"username\":\"bob\"", next, StringComparison.Ordinal);
    }

    private AccountRecord Stored(string username) =>
        Host.Accounts.Find(username) ?? throw new InvalidOperationException($"{username} is not stored");

    private async Task<HttpResponseMessage> UpdateAsync(string username, string json)
    {
        using StringContent body = new(json, Encoding.UTF8, "application/json");
        return await Host.Client.PutAsync(new Uri($"/api/accounts/{username}", UriKind.RelativeOrAbsolute), body);
    }
}
