using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Presence.Accounts;
using Presence.Security;
using Presence.Users;
using Xunit;

namespace Presence.Tests;

/// <summary>Settings, Users: create, change role, reset password and delete, admin only.</summary>
public sealed class UserEndpointsTests : ApiTest
{
    private static readonly string[] BobOnly = ["bob"];

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Host.Accounts.Upsert(new AccountRecord { Username = "alice" });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob" });
    }

    [Fact]
    public async Task Create_ReturnsATemporaryPasswordOnceAndForcesAChange()
    {
        using HttpResponseMessage response = await CreateAsync("newcomer", "Operator");
        JsonElement body = await JsonOf(response);
        string temporary = body.GetProperty("temporaryPassword").GetString() ?? string.Empty;

        UserRecord? created = Host.Users.FindByUsername("newcomer");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(created is { MustChangePassword: true, Role: Role.Operator } && PasswordHasher.Verify(temporary, created.PasswordHash));
        Assert.False(body.GetProperty("user").TryGetProperty("passwordHash", out _));
    }

    [Fact]
    public async Task Create_TheTemporaryPasswordExpiresAfter72Hours()
    {
        using HttpResponseMessage response = await CreateAsync("newcomer", "Operator");

        UserRecord? created = Host.Users.FindByUsername("newcomer");
        Assert.Equal(created?.CreatedAt + TimeSpan.FromHours(72), created?.TemporaryPasswordExpiresAt);
    }

    [Fact]
    public async Task List_TellsWhoseTemporaryPasswordExpired()
    {
        Host.Users.Add("late", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: true, TimeSpan.Zero);

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/users", UriKind.Relative));

        var expired = (await JsonOf(response)).EnumerateArray().ToDictionary(
            user => user.GetProperty("username").GetString() ?? string.Empty,
            user => user.GetProperty("temporaryPasswordExpired").GetBoolean());
        Assert.Equal((false, true), (expired[Host.Admin.Username], expired["late"]));
    }

    [Fact]
    public async Task Create_AVisitor_StoresTheAccountsAsNamedInTheStore()
    {
        using HttpResponseMessage response = await CreateAsync("viewer", "visitor", "ALICE", "alice", "bob");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["alice", "bob"], Host.Users.FindByUsername("viewer")?.Accounts);
    }

    [Theory]
    [InlineData("x", "Operator", new string[0], "username must be 3 to 32 characters: letters, digits, _ . -")]
    [InlineData("viewer", "Owner", new string[0], "role must be Admin, Operator or Visitor")]
    [InlineData("viewer", "Visitor", new string[0], "a visitor needs 1 to 100 linked Steam accounts")]
    [InlineData("viewer", "Visitor", new[] { "carol" }, "no Steam account named 'carol'")]
    public async Task Create_WithInvalidInput_Returns400(string username, string role, string[] accounts, string error)
    {
        using HttpResponseMessage response = await CreateAsync(username, role, accounts);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, await ErrorOf(response));
    }

    [Fact]
    public async Task Create_WithATakenUsername_Returns409()
    {
        using HttpResponseMessage response = await CreateAsync(Host.Admin.Username.ToUpperInvariant(), "Visitor", "alice");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task ChangeRole_SignsTheUserOut()
    {
        HttpClient operatorClient = Host.ClientFor(Role.Operator);
        UserRecord target = Host.Users.GetAll()[^1];

        using HttpResponseMessage change = await Host.Client.PutAsJsonAsync(
            new Uri($"/api/users/{target.Id}", UriKind.Relative), new { role = "Visitor", accounts = BobOnly });
        using HttpResponseMessage after = await operatorClient.GetAsync(new Uri("/api/accounts", UriKind.Relative));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Unauthorized), (change.StatusCode, after.StatusCode));
        Assert.Equal(Role.Visitor, Host.Users.FindById(target.Id)?.Role);
    }

    [Fact]
    public async Task ResetPassword_GivesATemporaryPasswordAndSignsTheUserOut()
    {
        HttpClient visitor = Host.ClientFor(Role.Visitor, "alice");
        UserRecord target = Host.Users.GetAll()[^1];

        using HttpResponseMessage reset = await Host.Client.PostAsync(new Uri($"/api/users/{target.Id}/reset-password", UriKind.Relative), null);
        string temporary = (await JsonOf(reset)).GetProperty("temporaryPassword").GetString() ?? string.Empty;
        using HttpResponseMessage after = await visitor.GetAsync(new Uri("/api/accounts", UriKind.Relative));

        UserRecord? changed = Host.Users.FindById(target.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.True(changed is { MustChangePassword: true } && PasswordHasher.Verify(temporary, changed.PasswordHash));
        Assert.Equal(changed?.UpdatedAt + TimeSpan.FromHours(72), changed?.TemporaryPasswordExpiresAt);
    }

    [Fact]
    public async Task Delete_RemovesTheUserAndTheirSessions()
    {
        HttpClient operatorClient = Host.ClientFor(Role.Operator);
        UserRecord target = Host.Users.GetAll()[^1];

        using HttpResponseMessage delete = await Host.Client.DeleteAsync(new Uri($"/api/users/{target.Id}", UriKind.Relative));
        using HttpResponseMessage after = await operatorClient.GetAsync(new Uri("/api/accounts", UriKind.Relative));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Unauthorized), (delete.StatusCode, after.StatusCode));
        Assert.Null(Host.Users.FindById(target.Id));
    }

    [Theory]
    [InlineData("DELETE", "")]
    [InlineData("POST", "/reset-password")]
    [InlineData("PUT", "")]
    public async Task OwnUser_CannotBeDeletedResetOrDemotedFromTheList(string method, string suffix)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), $"/api/users/{Host.Admin.Id}{suffix}")
        {
            Content = JsonContent.Create(new { role = "Operator" }),
        };

        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Role.Admin, Host.Users.FindById(Host.Admin.Id)?.Role);
    }

    [Fact]
    public async Task List_NeverShowsHashesOrStamps()
    {
        string json = await Host.Client.GetStringAsync(new Uri("/api/users", UriKind.Relative));

        Assert.DoesNotContain("pbkdf2", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Host.Admin.SecurityStamp, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_ShowsWhenEachUserLastSignedInAndNullForANewUser()
    {
        using HttpResponseMessage created = await CreateAsync("newcomer", "Operator");
        using HttpResponseMessage list = await Host.Client.GetAsync(new Uri("/api/users", UriKind.Relative));
        JsonElement users = await JsonOf(list);

        Assert.Equal(
            (JsonValueKind.String, JsonValueKind.Null),
            (LastSignInOf(users, Host.Admin.Username), LastSignInOf(users, "newcomer")));
    }

    private static JsonValueKind LastSignInOf(JsonElement users, string username) =>
        users.EnumerateArray().Single(user => user.GetProperty("username").GetString() == username)
            .GetProperty("lastSignInAt").ValueKind;

    private Task<HttpResponseMessage> CreateAsync(string username, string role, params string[] accounts) =>
        Host.Client.PostAsJsonAsync(new Uri("/api/users", UriKind.Relative), new { username, role, accounts });
}
