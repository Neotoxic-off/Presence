using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Steam;
using Presence.Users;
using Xunit;

namespace Presence.Tests;

/// <summary>A visitor sees their linked accounts only, without the sensitive parts; any other account looks absent.</summary>
public sealed class VisitorScopeTests : ApiTest
{
    private HttpClient? _visitor;

    private HttpClient Visitor => _visitor ?? throw new InvalidOperationException("not initialized");

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 570 });
        _visitor = Host.ClientFor(Role.Visitor, "alice");
    }

    [Fact]
    public async Task AccountList_HoldsOnlyTheLinkedAccountsWithoutSensitiveFields()
    {
        JsonElement accounts = await Visitor.GetFromJsonAsync<JsonElement>(new Uri("/api/accounts", UriKind.Relative));

        JsonElement alice = Assert.Single(accounts.EnumerateArray());
        Assert.Equal("alice", alice.GetProperty("username").GetString());
        Assert.All(
            ["tokenState", "tokenExpiresAt", "health", "lastError", "richPresence", "customGameTitle", "counters", "includeMessageText", "checklistToFix"],
            field => Assert.False(alice.TryGetProperty(field, out _), field));
    }

    [Fact]
    public async Task AccountList_ForAnOperator_HoldsEveryAccount()
    {
        JsonElement accounts = await Host.ClientFor(Role.Operator).GetFromJsonAsync<JsonElement>(new Uri("/api/accounts", UriKind.Relative));

        Assert.Equal(2, accounts.GetArrayLength());
    }

    [Theory]
    [InlineData("bob")]
    [InlineData("ghost")]
    public async Task AnotherOrMissingAccount_AnswersTheSame404(string username)
    {
        using HttpResponseMessage achievements = await Visitor.GetAsync(new Uri($"/api/accounts/{username}/achievements", UriKind.Relative));
        using HttpResponseMessage avatar = await Visitor.GetAsync(new Uri($"/api/players/{username}/avatar", UriKind.Relative));

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (achievements.StatusCode, avatar.StatusCode));
    }

    [Fact]
    public async Task OwnAccount_IsReachable()
    {
        using HttpResponseMessage response = await Visitor.GetAsync(new Uri("/api/accounts/ALICE/achievements", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Stream_PushesOnlyTheLinkedAccounts()
    {
        using HttpResponseMessage response = await Visitor.GetAsync(
            new Uri("/api/accounts/stream", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead);
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync());

        string? line = await reader.ReadLineAsync();

        JsonElement pushed = JsonSerializer.Deserialize<JsonElement>(line?["data: ".Length..] ?? "[]");
        Assert.Equal(["alice"], pushed.EnumerateArray().Select(account => account.GetProperty("username").GetString()));
        Assert.False(pushed[0].TryGetProperty("tokenState", out _));
    }

    [Fact]
    public async Task Stream_WhenTheSessionIsRevoked_Ends()
    {
        (UserRecord user, string token) = SignIn(Role.Visitor, "alice");
        using StreamReader stream = await OpenStreamAsync(token);
        Assert.Equal("alice", await NextPushAsync(stream));

        Host.Sessions.Revoke(token);

        Assert.Null(await NextPushAsync(stream));
        Assert.Equal(user.Id, Host.Users.FindById(user.Id)?.Id);
    }

    [Fact]
    public async Task Stream_WhenTheUserIsDemoted_Ends()
    {
        (UserRecord user, string token) = SignIn(Role.Operator);
        using StreamReader stream = await OpenStreamAsync(token);
        Assert.Equal("alice,bob", await NextPushAsync(stream));

        Host.Users.Update(user.Id, Role.Visitor, ["alice"]);

        Assert.Null(await NextPushAsync(stream));
    }

    [Fact]
    public async Task Stream_WhenAVisitorIsUnlinkedFromAnAccount_StopsPushingIt()
    {
        (UserRecord user, string token) = SignIn(Role.Visitor, "alice", "bob");
        using StreamReader stream = await OpenStreamAsync(token);
        Assert.Equal("alice,bob", await NextPushAsync(stream));

        Host.Users.Update(user.Id, Role.Visitor, ["alice"]);

        Assert.Equal("alice", await NextPushAsync(stream));
    }

    [Fact]
    public async Task Events_HoldOnlyTheLinkedAccountsNonSensitiveLines()
    {
        await File.WriteAllTextAsync(Path.Combine(Host.DataDirectory, "events.json"), JsonSerializer.Serialize(new[]
        {
            new ActivityEvent("2026-12-01T12:00:03Z", "alice", "info", "Playing CS2"),
            new ActivityEvent("2026-12-01T12:00:02Z", "alice", "success", "Refresh token renewed"),
            new ActivityEvent("2026-12-01T12:00:02Z", "alice", "success", "Key AAAAA-BBBBB-CCCCC: Activated"),
            new ActivityEvent("2026-12-01T12:00:02Z", "alice", "info", "License removed — Some DLC"),
            new ActivityEvent("2026-12-01T12:00:02Z", "alice", "warning", "Email changed"),
            new ActivityEvent("2026-12-01T12:00:01Z", "bob", "info", "Playing Dota 2"),
        }));
        Host.Services.GetRequiredService<PresenceManager>().ReloadData();

        JsonElement events = await Visitor.GetFromJsonAsync<JsonElement>(new Uri("/api/events", UriKind.Relative));

        Assert.Equal(["Playing CS2"], events.EnumerateArray().Select(line => line.GetProperty("message").GetString()));
    }

    [Fact]
    public async Task Notifications_HoldOnlyTheLinkedAccountsNonSensitiveItems()
    {
        Host.Services.GetRequiredService<NotificationFeed>().Add(
        [
            new NotificationDraft("alice", "Goal reached", "CS2: 10 h", NotificationFeed.Success),
            new NotificationDraft("alice", "New sign-in", "A new device signed in", NotificationFeed.Warning),
            new NotificationDraft("alice", "New message", "From Kim: see you tonight", NotificationFeed.Info),
            new NotificationDraft("alice", "Password changed", "Steam reports a change to this account's sign-in details.", NotificationFeed.Warning),
            new NotificationDraft("bob", "Goal reached", "Dota 2: 5 h", NotificationFeed.Success),
            new NotificationDraft(null, "Free game", "Something is free", NotificationFeed.Info),
        ]);

        JsonElement page = await Visitor.GetFromJsonAsync<JsonElement>(new Uri("/api/notifications", UriKind.Relative));

        Assert.Equal(["CS2: 10 h"], page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("detail").GetString()));
        Assert.Equal(1, page.GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task Notifications_ReadByAVisitor_StayUnreadForTheAdmin()
    {
        NotificationFeed feed = Host.Services.GetRequiredService<NotificationFeed>();
        feed.Add([new NotificationDraft("alice", "Goal reached", "CS2: 10 h", NotificationFeed.Success)]);

        using HttpResponseMessage read = await Visitor.PostAsJsonAsync(new Uri("/api/notifications/read", UriKind.Relative), new { upTo = 1 });
        JsonElement visitorPage = await Visitor.GetFromJsonAsync<JsonElement>(new Uri("/api/notifications", UriKind.Relative));
        JsonElement adminPage = await Host.Client.GetFromJsonAsync<JsonElement>(new Uri("/api/notifications", UriKind.Relative));

        Assert.Equal((0, 1), (visitorPage.GetProperty("unread").GetInt32(), adminPage.GetProperty("unread").GetInt32()));
    }

    [Fact]
    public async Task DeletedAccount_LeavesTheVisitorsList()
    {
        using HttpResponseMessage delete = await Host.Client.DeleteAsync(new Uri("/api/accounts/alice", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty(Host.Users.GetAll().Single(user => user.Role == Role.Visitor).Accounts);
    }

    private (UserRecord User, string Token) SignIn(Role role, params string[] accounts)
    {
        (_, UserRecord? user) = Host.Users.Add($"stream-{role}", ApiHost.PasswordHash, role, accounts, mustChangePassword: false);
        Assert.NotNull(user);
        return (user, Host.Sessions.Create(user));
    }

    private async Task<StreamReader> OpenStreamAsync(string token)
    {
        HttpResponseMessage response = await Host.SignedIn(token).GetAsync(
            new Uri("/api/accounts/stream", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead);
        return new StreamReader(await response.Content.ReadAsStreamAsync());
    }

    /// <summary>The account names of the next push, comma-joined, or null once the server ended the stream.</summary>
    private static async Task<string?> NextPushAsync(StreamReader stream)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (await stream.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                return string.Join(',', JsonSerializer.Deserialize<JsonElement>(line["data: ".Length..]).EnumerateArray()
                    .Select(account => account.GetProperty("username").GetString()));
            }
        }

        return null;
    }
}
