using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Presence.Accounts;
using Presence.Api;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The account API on a real Kestrel host: every validation error, the
/// partial-update rules and the commands that only need a stopped account.
/// No test starts a worker, so nothing reaches Steam.
/// </summary>
public sealed class AccountEndpointsTests : ApiTest
{
    private const string Webhook = "https://discord.com/api/webhooks/1/token";
    private const string Password = "hunter2-secret";
    private const string SharedSecret = "c2hhcmVkLXNlY3JldA==";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Host.Accounts.Upsert(new AccountRecord
        {
            Username = "alice",
            Password = Password,
            GuardCode = "AB12C",
            AppId = 730,
            ExtraAppIds = [570],
            GameName = "CS2",
            AutoStart = false,
            HumanizeHoursPerDay = 3,
            Profile = BehaviorProfile.Human,
            RichPresence = new Dictionary<string, string> { ["status"] = "idle" },
            SharedSecret = SharedSecret,
            DiscordWebhookUrl = Webhook,
            GoalHours = 10,
            GoalHoursByApp = new Dictionary<uint, double> { [730] = 10, [570] = 5 },
        });
    }

    public static TheoryData<string> InvalidUsernames => new()
    {
        "ab",
        new string('a', 65),
        "../evil",
        "a b c",
        "bob!",
        "tokens/../x",
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_WithoutUsername_Returns400(string? username)
    {
        using HttpResponseMessage response = await CreateAsync(new { username });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("username is required", await ErrorOf(response));
    }

    [Theory]
    [MemberData(nameof(InvalidUsernames))]
    public async Task Create_WithAnUnusableUsername_Returns400AndStoresNothing(string username)
    {
        using HttpResponseMessage response = await CreateAsync(new { username });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AccountRecord.UsernameError, await ErrorOf(response));
        Assert.Single(Host.Accounts.GetAll());
    }

    [Theory]
    [InlineData("bob")]
    [InlineData("a_long-name_0123456789012345678901234567890123456789012345678901")]
    public async Task Create_AtTheUsernameLengthLimits_Returns201(string username)
    {
        using HttpResponseMessage response = await CreateAsync(new { username });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(Host.Accounts.Find(username));
    }

    [Fact]
    public async Task Create_WithAControlCharacterTitle_Returns400()
    {
        using HttpResponseMessage response = await CreateAsync(new { username = "bob", customGameTitle = "bad\u0007" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(CustomGameTitle.Error, await ErrorOf(response));
    }

    [Theory]
    [InlineData("alice", "alice")]
    [InlineData("ALICE", "ALICE")]
    [InlineData("  alice ", "alice")]
    public async Task Create_WhenTheNameExistsInAnyCase_Returns409(string username, string named)
    {
        using HttpResponseMessage response = await CreateAsync(new { username });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal($"account '{named}' already exists", await ErrorOf(response));
    }

    [Fact]
    public async Task Create_WithEveryField_StoresTheSanitizedRecord()
    {
        using HttpResponseMessage response = await CreateAsync(new
        {
            username = " bob ",
            password = " pw ",
            guardCode = "",
            appId = 730,
            extraAppIds = new uint[] { 0, 730, 570, 570, 440 },
            gameName = " CS2 ",
            autoStart = false,
            humanizeHours = 25,
            profile = "nerd",
            richPresence = new Dictionary<string, string> { ["status"] = " playing ", [" "] = "x", ["empty"] = " " },
            sharedSecret = "s3",
            goalHours = 12,
            discordWebhookUrl = Webhook,
            customGameTitle = " Idle ",
        });

        AccountRecord? stored = Host.Accounts.Find("bob");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/accounts/bob", response.Headers.Location?.OriginalString);
        Assert.Equivalent(
            new
            {
                Password = "pw",
                GuardCode = (string?)null,
                AppId = 730u,
                ExtraAppIds = new uint[] { 570, 440 },
                GameName = "CS2",
                AutoStart = false,
                HumanizeHoursPerDay = 20.0,
                Profile = BehaviorProfile.Nerd,
                RichPresence = new Dictionary<string, string> { ["status"] = "playing" },
                SharedSecret = "s3",
                DiscordWebhookUrl = Webhook,
                GoalHours = 12.0,
                CustomGameTitle = "Idle",
            },
            stored);
    }

    [Fact]
    public async Task Create_WithOnlyAUsername_StoresTheDefaults()
    {
        using HttpResponseMessage response = await CreateAsync(new { username = "bob" });

        AccountRecord? stored = Host.Accounts.Find("bob");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equivalent(
            new
            {
                Password = (string?)null,
                AppId = 0u,
                ExtraAppIds = Array.Empty<uint>(),
                AutoStart = true,
                HumanizeHoursPerDay = 0.0,
                Profile = BehaviorProfile.Custom,
                RichPresence = (Dictionary<string, string>?)null,
                DiscordWebhookUrl = (string?)null,
                CustomGameTitle = (string?)null,
            },
            stored);
    }

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(440u, 440u)]
    public async Task Create_StoresTheAppIdOnlyWhenPositive(uint appId, uint expected)
    {
        using HttpResponseMessage response = await CreateAsync(new { username = "bob", appId });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expected, Stored("bob").AppId);
    }

    [Theory]
    [InlineData("human", nameof(BehaviorProfile.Human))]
    [InlineData("SHARED", nameof(BehaviorProfile.Shared))]
    [InlineData(" Nerd ", nameof(BehaviorProfile.Nerd))]
    [InlineData("bogus", nameof(BehaviorProfile.Custom))]
    [InlineData("", nameof(BehaviorProfile.Custom))]
    [InlineData("1", nameof(BehaviorProfile.Custom))]
    [InlineData("7", nameof(BehaviorProfile.Custom))]
    [InlineData("Human,Nerd", nameof(BehaviorProfile.Custom))]
    public async Task Create_AcceptsAProfileByItsNameOnly(string profile, string expected)
    {
        using HttpResponseMessage response = await CreateAsync(new { username = "bob", profile });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("bob")?.Profile.ToString());
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(7.5, 7.5)]
    [InlineData(20, 20)]
    [InlineData(20.5, 20)]
    public async Task Create_ClampsHumanizeHoursToZeroToTwenty(double hours, double expected)
    {
        using HttpResponseMessage response = await CreateAsync(new { username = "bob", humanizeHours = hours });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("bob")?.HumanizeHoursPerDay);
    }

    [Theory]
    [InlineData(Webhook, Webhook)]
    [InlineData("https://discordapp.com/api/webhooks/1/x", "https://discordapp.com/api/webhooks/1/x")]
    [InlineData(" https://ptb.discord.com/api/webhooks/1/x ", "https://ptb.discord.com/api/webhooks/1/x")]
    [InlineData("http://discord.com/api/webhooks/1/x", null)]
    [InlineData("https://evil.example/api/webhooks/1/x", null)]
    [InlineData("https://discord.com/channels/1", null)]
    [InlineData("not a url", null)]
    [InlineData("  ", null)]
    public async Task Create_KeepsOnlyHttpsDiscordWebhooks(string url, string? expected)
    {
        using HttpResponseMessage response = await CreateAsync(new { username = "bob", discordWebhookUrl = url });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("bob")?.DiscordWebhookUrl);
    }

    [Fact]
    public async Task Create_CapsExtraAppIdsAtThirty()
    {
        uint[] extras = Enumerable.Range(1, 40).Select(id => (uint)id).ToArray();

        using HttpResponseMessage response = await CreateAsync(new { username = "bob", extraAppIds = extras });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(extras.Take(30), Host.Accounts.Find("bob")?.ExtraAppIds);
    }

    [Fact]
    public async Task List_ReturnsEveryAccountWithFlagsInsteadOfSecrets()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts", UriKind.RelativeOrAbsolute));

        string body = await response.Content.ReadAsStringAsync();
        JsonElement alice = JsonDocument.Parse(body).RootElement[0];
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            ("alice", true, true, true, "Human", "Stopped", "missing", "CS2"),
            (alice.GetProperty("username").GetString(),
                alice.GetProperty("hasPassword").GetBoolean(),
                alice.GetProperty("hasSharedSecret").GetBoolean(),
                alice.GetProperty("hasDiscordWebhook").GetBoolean(),
                alice.GetProperty("profile").GetString(),
                alice.GetProperty("status").GetString(),
                alice.GetProperty("tokenState").GetString(),
                alice.GetProperty("gameName").GetString()));
        Assert.DoesNotContain(Password, body, StringComparison.Ordinal);
        Assert.DoesNotContain(SharedSecret, body, StringComparison.Ordinal);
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
    [InlineData("{}", Password)]
    [InlineData("""{"password":""}""", Password)]
    [InlineData("""{"password":"  "}""", Password)]
    [InlineData("""{"password":" fresh "}""", "fresh")]
    public async Task Update_ChangesThePasswordOnlyWhenOneIsSent(string json, string expected)
    {
        using HttpResponseMessage response = await UpdateAsync("alice", json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("alice")?.Password);
    }

    [Theory]
    [InlineData("{}", "AB12C")]
    [InlineData("""{"guardCode":""}""", null)]
    [InlineData("""{"guardCode":" X9Y8Z "}""", "X9Y8Z")]
    public async Task Update_GuardCode_AbsentKeepsEmptyClears(string json, string? expected)
    {
        using HttpResponseMessage response = await UpdateAsync("alice", json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("alice")?.GuardCode);
    }

    [Theory]
    [InlineData("{}", SharedSecret)]
    [InlineData("""{"sharedSecret":""}""", SharedSecret)]
    [InlineData("""{"sharedSecret":"bmV3"}""", "bmV3")]
    public async Task Update_ChangesTheSharedSecretOnlyWhenOneIsSent(string json, string expected)
    {
        using HttpResponseMessage response = await UpdateAsync("alice", json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("alice")?.SharedSecret);
    }

    [Theory]
    [InlineData("{}", Webhook)]
    [InlineData("""{"discordWebhookUrl":""}""", null)]
    [InlineData("""{"discordWebhookUrl":"https://evil.example/api/webhooks/1"}""", null)]
    [InlineData("""{"discordWebhookUrl":"https://discord.com/api/webhooks/2/b"}""", "https://discord.com/api/webhooks/2/b")]
    public async Task Update_Webhook_AbsentKeepsEmptyOrInvalidClears(string json, string? expected)
    {
        using HttpResponseMessage response = await UpdateAsync("alice", json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("alice")?.DiscordWebhookUrl);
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

    private Task<HttpResponseMessage> CreateAsync<T>(T body) => Host.Client.PostAsJsonAsync("/api/accounts", body);

    private async Task<HttpResponseMessage> UpdateAsync(string username, string json)
    {
        using StringContent body = new(json, Encoding.UTF8, "application/json");
        return await Host.Client.PutAsync(new Uri($"/api/accounts/{username}", UriKind.RelativeOrAbsolute), body);
    }
}
