using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Presence.Api;
using Presence.Notifications;
using Presence.Security;
using Presence.Users;
using Serilog.Events;
using Xunit;

namespace Presence.Tests;

/// <summary>Sign-in with a username and password, the session it opens, sign-out, who am I and the own password change.</summary>
public sealed class AuthEndpointsTests : ApiTest
{
    private const string ClientA = "203.0.113.10";
    private const string ClientB = "203.0.113.20";
    private const string PhoneEndpoint = "https://fcm.googleapis.com/fcm/send/phone";
    private const string DeskEndpoint = "https://fcm.googleapis.com/fcm/send/desk";

    private readonly ManualClock _clock = new();
    private readonly LogCapture _log = new();

    [Theory]
    [InlineData("Admin-1")]
    [InlineData("ADMIN-1")]
    public async Task Login_WithTheRightPassword_ReturnsATokenThatOpensTheApi(string username)
    {
        using HttpResponseMessage login = await LoginAsync(username, ApiHost.Password, ClientA);
        string token = (await JsonOf(login)).GetProperty("token").GetString() ?? string.Empty;

        using HttpResponseMessage response = await Host.SignedIn(token).GetAsync(new Uri("/api/accounts", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Admin-1", "wrong-password-123")]
    [InlineData("nobody", ApiHost.Password)]
    [InlineData("not a valid name!", ApiHost.Password)]
    [InlineData("Admin-1", "")]
    public async Task Login_WithWrongCredentials_AnswersOneGenericError(string username, string password)
    {
        using HttpResponseMessage response = await LoginAsync(username, password, ClientA);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(AuthEndpoints.WrongCredentials, await ErrorOf(response));
    }

    [Fact]
    public async Task Login_PastTheFreeFailures_AsksToWaitEvenWithTheRightPassword()
    {
        await FailLoginsAsync("Admin-1", ClientA, LoginThrottle.FreeFailuresPerName);

        using HttpResponseMessage response = await LoginAsync("Admin-1", ApiHost.Password, ClientA);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(AuthEndpoints.TooManyAttempts, await ErrorOf(response));
        Assert.Equal(TimeSpan.FromSeconds(1), response.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task Login_OnceTheWaitIsOver_AcceptsTheRightPassword()
    {
        await FailLoginsAsync("Admin-1", ClientA, LoginThrottle.FreeFailuresPerName + 30);

        _clock.Now += LoginThrottle.MaxDelay;
        using HttpResponseMessage response = await LoginAsync("Admin-1", ApiHost.Password, ClientA);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Login_ForASlowedName_WaitsFromEveryClient()
    {
        await FailLoginsAsync("Admin-1", ClientA, LoginThrottle.FreeFailuresPerName);

        using HttpResponseMessage response = await LoginAsync("admin-1", ApiHost.Password, ClientB);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Login_FromAClientGuessingManyNames_SlowsThatClientOnly()
    {
        for (int name = 0; name < LoginThrottle.FreeFailuresPerClient; name++)
        {
            await FailLoginsAsync($"guess-{name}", ClientA, 1);
        }

        using HttpResponseMessage slowed = await LoginAsync("Admin-1", ApiHost.Password, ClientA);
        using HttpResponseMessage other = await LoginAsync("Admin-1", ApiHost.Password, ClientB);

        Assert.Equal((HttpStatusCode.TooManyRequests, HttpStatusCode.OK), (slowed.StatusCode, other.StatusCode));
    }

    [Fact]
    public async Task Login_FromAddressesOfOneIpv6Slash64_CountsAsOneClient()
    {
        for (int name = 0; name < LoginThrottle.FreeFailuresPerClient; name++)
        {
            await FailLoginsAsync($"guess-{name}", $"2001:db8:1:2::{name + 1:x}", 1);
        }

        using HttpResponseMessage response = await LoginAsync("Admin-1", ApiHost.Password, "2001:db8:1:2:abcd::1");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Login_ThatFails_LogsTheNameAndClientButNeverThePassword()
    {
        await LoginAsync("Admin-1", "hunter2-hunter2-secret", ClientA);

        string logged = string.Join('\n', _log.Messages(LogEventLevel.Warning));
        Assert.Contains("\"Admin-1\" from \"203.0.113.10\"", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", logged, StringComparison.Ordinal);
    }

    private protected override Task<ApiHost> StartHostAsync() =>
        ApiHost.StartAsync(replaceServices: services => services.AddSingleton(new LoginThrottle(_clock, _log.Logger)));

    [Fact]
    public async Task Api_WithoutASession_AnswersSignInFirst()
    {
        using HttpResponseMessage response = await Host.Anonymous().GetAsync(new Uri("/api/events", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("sign in first", await ErrorOf(response));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-session-token")]
    public async Task Api_WithADeadToken_Returns401(string token)
    {
        using HttpResponseMessage response = await Host.SignedIn(token).GetAsync(new Uri("/api/events", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logout_RevokesTheSession()
    {
        HttpClient client = Host.SignedIn(Host.Sessions.Create(Host.Admin));

        using HttpResponseMessage logout = await client.PostAsync(new Uri("/api/auth/logout", UriKind.Relative), null);
        using HttpResponseMessage after = await client.GetAsync(new Uri("/api/events", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Me_DescribesTheSignedInUser()
    {
        HttpClient visitor = Host.ClientFor(Role.Visitor, "alice");

        JsonElement me = await visitor.GetFromJsonAsync<JsonElement>(new Uri("/api/auth/me", UriKind.Relative));

        Assert.Equal(
            ("Visitor", "alice", false, "dev"),
            (me.GetProperty("role").GetString(),
                me.GetProperty("accounts")[0].GetString(),
                me.GetProperty("mustChangePassword").GetBoolean(),
                me.GetProperty("version").GetString()));
    }

    [Fact]
    public async Task ChangePassword_WithAWrongCurrentPassword_KeepsTheOldOne()
    {
        using HttpResponseMessage response = await ChangePasswordAsync(Host.Client, "wrong-password-123", "a-brand-new-password");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("the current password is wrong", await ErrorOf(response));
        Assert.Equal(ApiHost.PasswordHash, Host.Users.FindById(Host.Admin.Id)?.PasswordHash);
    }

    [Theory]
    [InlineData("short-pass1")]
    [InlineData(ApiHost.Password)]
    public async Task ChangePassword_ToATooShortOrUnchangedPassword_Returns400(string newPassword)
    {
        using HttpResponseMessage response = await ChangePasswordAsync(Host.Client, ApiHost.Password, newPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ChangePassword_KeepsThisSessionAndSignsOutTheOthers()
    {
        HttpClient other = Host.SignedIn(Host.Sessions.Create(Host.Admin));

        using HttpResponseMessage change = await ChangePasswordAsync(Host.Client, ApiHost.Password, "a-brand-new-password");
        using HttpResponseMessage mine = await Host.Client.GetAsync(new Uri("/api/events", UriKind.Relative));
        using HttpResponseMessage theirs = await other.GetAsync(new Uri("/api/events", UriKind.Relative));

        Assert.Equal(
            (HttpStatusCode.NoContent, HttpStatusCode.OK, HttpStatusCode.Unauthorized),
            (change.StatusCode, mine.StatusCode, theirs.StatusCode));
    }

    [Fact]
    public void ChangePassword_AfterARoleChangeSinceTheSessionWasChecked_Returns401AndDoesNotRebind()
    {
        (_, UserRecord? user) = Host.Users.Add("runner", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: false);
        Assert.NotNull(user);
        string token = Host.Sessions.Create(user);
        ClaimsPrincipal checkedSession = SessionAuthenticationHandler.PrincipalOf(Host.Sessions.Resolve(token) ?? user);
        Host.Users.Update(user.Id, Role.Visitor, []);
        DefaultHttpContext http = new();
        http.Request.Headers[SessionAuthenticationHandler.SessionHeader] = token;

        IResult result = AuthEndpoints.ChangePassword(
            new ChangePasswordRequest(ApiHost.Password, "a-brand-new-password"),
            checkedSession,
            http.Request,
            Host.Users,
            Host.Sessions,
            Host.Services.GetRequiredService<LoginThrottle>());

        Assert.Equal(StatusCodes.Status401Unauthorized, (result as IStatusCodeHttpResult)?.StatusCode);
        Assert.Null(Host.Sessions.Resolve(token));
        Assert.Equal(ApiHost.PasswordHash, Host.Users.FindById(user.Id)?.PasswordHash);
    }

    [Theory]
    [InlineData(0, HttpStatusCode.Unauthorized)]
    [InlineData(72, HttpStatusCode.OK)]
    public async Task Login_WithATemporaryPassword_WorksOnlyUntilItExpires(int hoursLeft, HttpStatusCode expected)
    {
        Host.Users.Add(
            "newcomer", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: true, TimeSpan.FromHours(hoursLeft));

        using HttpResponseMessage response = await LoginAsync("newcomer", ApiHost.Password, ClientA);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithAnExpiredTemporaryPassword_AnswersTheWrongPasswordError()
    {
        Host.Users.Add("newcomer", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: true, TimeSpan.Zero);

        using HttpResponseMessage response = await LoginAsync("newcomer", ApiHost.Password, ClientA);

        Assert.Equal(AuthEndpoints.WrongCredentials, await ErrorOf(response));
    }

    [Fact]
    public async Task MustChangePassword_StillReadsTheSetupState()
    {
        (_, UserRecord? user) = Host.Users.Add("newcomer", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: true);
        HttpClient client = Host.SignedIn(Host.Sessions.Create(user ?? throw new InvalidOperationException()));

        using HttpResponseMessage setup = await client.GetAsync(new Uri("/api/setup", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
    }

    [Fact]
    public async Task MustChangePassword_AllowsOnlyMeAndThePasswordChange()
    {
        (_, UserRecord? user) = Host.Users.Add("newcomer", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: true);
        HttpClient client = Host.SignedIn(Host.Sessions.Create(user ?? throw new InvalidOperationException()));

        using HttpResponseMessage blocked = await client.GetAsync(new Uri("/api/accounts", UriKind.Relative));
        using HttpResponseMessage me = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative));
        using HttpResponseMessage change = await ChangePasswordAsync(client, ApiHost.Password, "a-brand-new-password");
        using HttpResponseMessage unblocked = await client.GetAsync(new Uri("/api/accounts", UriKind.Relative));

        Assert.Equal("change your password first", await ErrorOf(blocked));
        Assert.Equal(
            (HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.OK),
            (blocked.StatusCode, me.StatusCode, change.StatusCode, unblocked.StatusCode));
    }

    [Fact]
    public async Task Backup_HoldsTheUsersButNeitherSessionsNorTheSecretsKey()
    {
        await File.WriteAllTextAsync(Path.Combine(Host.DataDirectory, "secrets.key"), "key");

        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.Relative));

        using ZipArchive archive = new(new MemoryStream(zip));
        Assert.Contains(archive.Entries, entry => entry.Name == "users.json");
        Assert.DoesNotContain(archive.Entries, entry => entry.Name is "secrets.key" or "sessions.json");
    }

    private async Task FailLoginsAsync(string username, string client, int count)
    {
        for (int attempt = 0; attempt < count; attempt++)
        {
            using HttpResponseMessage response = await LoginAsync(username, "wrong-password-123", client);
        }
    }

    [Fact]
    public async Task Sessions_ListTheDeviceOfEachSignInAndEndOneById()
    {
        string phone = await TokenAsync("Phone/1.0");
        HttpClient desk = Host.SignedIn(await TokenAsync("Desk/2.0"));

        using HttpResponseMessage list = await desk.GetAsync(new Uri("/api/auth/sessions", UriKind.Relative));
        string phoneId = (await JsonOf(list)).EnumerateArray()
            .Single(session => session.GetProperty("device").GetString() == "Phone/1.0")
            .GetProperty("id").GetString() ?? string.Empty;
        using HttpResponseMessage revoked = await desk.DeleteAsync(new Uri($"/api/auth/sessions/{phoneId}", UriKind.Relative));
        using HttpResponseMessage phoneAfter = await Host.SignedIn(phone).GetAsync(new Uri("/api/accounts", UriKind.Relative));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Unauthorized), (revoked.StatusCode, phoneAfter.StatusCode));
    }

    [Fact]
    public async Task RevokeOthers_StopsThePushesOfTheBrowsersSignedOut()
    {
        HttpClient desk = await PhoneAndDeskSubscribedAsync();

        using HttpResponseMessage revoked = await desk.PostAsync(new Uri("/api/auth/sessions/revoke-others", UriKind.Relative), null);

        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal([DeskEndpoint], PushedEndpoints());
    }

    [Fact]
    public async Task ChangePassword_StopsThePushesOfTheOtherBrowsers()
    {
        HttpClient desk = await PhoneAndDeskSubscribedAsync();

        using HttpResponseMessage changed = await ChangePasswordAsync(desk, ApiHost.Password, "a-brand-new-password");

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal([DeskEndpoint], PushedEndpoints());
    }

    [Fact]
    public async Task ChangePassword_WhenRefused_KeepsEveryBrowsersPushes()
    {
        HttpClient desk = await PhoneAndDeskSubscribedAsync();

        using HttpResponseMessage refused = await ChangePasswordAsync(desk, "wrong-password-123", "a-brand-new-password");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal([PhoneEndpoint, DeskEndpoint], PushedEndpoints());
    }

    [Fact]
    public async Task RevokeOthers_AfterSigningInAgainOnTheSameBrowser_KeepsItsPushesAndPreset()
    {
        HttpClient before = Host.SignedIn(await TokenAsync("Phone/1.0"));
        await SubscribeAsync(before, PhoneEndpoint);
        PushSubscriptionStore phones = Host.Services.GetRequiredService<PushSubscriptionStore>();
        phones.SetPreset(Host.Admin.Id, phones.Of(Host.Admin.Id).Single().Id, PushPreset.Everything);
        HttpClient again = Host.SignedIn(await TokenAsync("Phone/1.0"));

        using HttpResponseMessage rebound = await again.PostAsJsonAsync(
            new Uri("/api/push/rebind", UriKind.Relative), new { endpoint = PhoneEndpoint });
        using HttpResponseMessage revoked = await again.PostAsync(new Uri("/api/auth/sessions/revoke-others", UriKind.Relative), null);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (rebound.StatusCode, revoked.StatusCode));
        Assert.Equal(PushPreset.Everything, Assert.Single(phones.Of(Host.Admin.Id)).Preset);
    }

    [Fact]
    public async Task Rebind_ForADeviceTheServerDoesNotHave_Returns404AndAddsNothing()
    {
        HttpClient desk = Host.SignedIn(await TokenAsync("Desk/2.0"));

        using HttpResponseMessage rebound = await desk.PostAsJsonAsync(
            new Uri("/api/push/rebind", UriKind.Relative), new { endpoint = DeskEndpoint });

        Assert.Equal(HttpStatusCode.NotFound, rebound.StatusCode);
        Assert.Empty(PushedEndpoints());
    }

    [Fact]
    public async Task RevokeOneSession_StopsThePushesOfThatBrowser()
    {
        HttpClient desk = await PhoneAndDeskSubscribedAsync();
        using HttpResponseMessage list = await desk.GetAsync(new Uri("/api/auth/sessions", UriKind.Relative));
        string phoneId = (await JsonOf(list)).EnumerateArray()
            .Single(session => session.GetProperty("device").GetString() == "Phone/1.0")
            .GetProperty("id").GetString() ?? string.Empty;

        using HttpResponseMessage revoked = await desk.DeleteAsync(new Uri($"/api/auth/sessions/{phoneId}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal([DeskEndpoint], PushedEndpoints());
    }

    /// <summary>Admin-1 signed in on a phone and a desk, each with notifications on; returns the desk.</summary>
    private async Task<HttpClient> PhoneAndDeskSubscribedAsync()
    {
        HttpClient phone = Host.SignedIn(await TokenAsync("Phone/1.0"));
        HttpClient desk = Host.SignedIn(await TokenAsync("Desk/2.0"));
        await SubscribeAsync(phone, PhoneEndpoint);
        await SubscribeAsync(desk, DeskEndpoint);
        return desk;
    }

    private static async Task SubscribeAsync(HttpClient client, string endpoint)
    {
        (string p256dh, string auth) = PushSubscriptionStoreTests.NewKeys();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/push/subscriptions", UriKind.Relative), new { endpoint, keys = new { p256dh, auth } });
        response.EnsureSuccessStatusCode();
    }

    private string[] PushedEndpoints() =>
        [.. Host.Services.GetRequiredService<PushSubscriptionStore>().Of(Host.Admin.Id).Select(subscription => subscription.Endpoint)];

    /// <summary>Signs Admin-1 in from a browser that sends <paramref name="userAgent"/>.</summary>
    private async Task<string> TokenAsync(string userAgent)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { username = "Admin-1", password = ApiHost.Password }),
        };
        request.Headers.Add(AuthEndpoints.ClientAddressHeader, ClientA);
        request.Headers.UserAgent.ParseAdd(userAgent);
        using HttpResponseMessage response = await Host.Anonymous().SendAsync(request);
        return (await JsonOf(response)).GetProperty("token").GetString() ?? string.Empty;
    }

    private async Task<HttpResponseMessage> LoginAsync(string username, string password, string clientAddress)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { username, password }),
        };
        request.Headers.Add(AuthEndpoints.ClientAddressHeader, clientAddress);
        return await Host.Anonymous().SendAsync(request);
    }

    private static Task<HttpResponseMessage> ChangePasswordAsync(HttpClient client, string currentPassword, string newPassword) =>
        client.PostAsJsonAsync(new Uri("/api/auth/password", UriKind.Relative), new { currentPassword, newPassword });
}
