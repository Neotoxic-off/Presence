using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Presence.Api;
using Presence.Security;
using Presence.Users;
using Xunit;

namespace Presence.Tests;

/// <summary>API tokens over HTTP: issued from a session only, capped at the owner's role, ended with the owner's credentials.</summary>
public sealed class ApiTokenEndpointsTests : ApiTest
{
    private const string ClientA = "203.0.113.10";
    private const string ClientB = "203.0.113.20";

    private static readonly Uri Tokens = new("/api/tokens", UriKind.Relative);
    private static readonly Uri Accounts = new("/api/accounts", UriKind.Relative);
    private static readonly Uri Users = new("/api/users", UriKind.Relative);

    [Fact]
    public async Task Create_ReturnsAPrefixedSecretOnce_AndStoresOnlyItsHashAndTail()
    {
        using HttpResponseMessage response = await CreateAsync(Host.Client, "ci", "Operator");
        JsonElement body = await JsonOf(response);
        string secret = body.GetProperty("token").GetString() ?? string.Empty;
        string list = await Host.Client.GetStringAsync(Tokens);
        string file = await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "api-tokens.json"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Matches("^prs_[A-Za-z0-9_-]{43}$", secret);
        Assert.Equal(secret[^4..], body.GetProperty("apiToken").GetProperty("tail").GetString());
        Assert.DoesNotContain(secret, list, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, file, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Token_OpensTheApiWithItsOwnRole_NotTheCreators()
    {
        HttpClient token = TokenClient(await SecretAsync(Host.Client, "Operator"));

        using HttpResponseMessage operatorRead = await token.GetAsync(Accounts);
        using HttpResponseMessage adminRead = await token.GetAsync(Users);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden), (operatorRead.StatusCode, adminRead.StatusCode));
    }

    [Fact]
    public async Task Create_WithoutAnExpiry_Lasts90Days_AndAYearIsAccepted()
    {
        JsonElement byDefault = (await JsonOf(await CreateAsync(Host.Client, "default", "Admin"))).GetProperty("apiToken");
        JsonElement aYear = (await JsonOf(await CreateAsync(Host.Client, "year", "Admin", ApiTokenEndpoints.MaxDays))).GetProperty("apiToken");

        Assert.Equal(
            (TimeSpan.FromDays(90), TimeSpan.FromDays(365)),
            (LifetimeOf(byDefault), LifetimeOf(aYear)));
    }

    [Theory]
    [InlineData("ci", "Visitor", null, "role must be Admin or Operator")]
    [InlineData("ci", "Owner", null, "role must be Admin or Operator")]
    [InlineData("", "Operator", null, "name must be 1 to 64 characters")]
    [InlineData("   ", "Operator", null, "name must be 1 to 64 characters")]
    [InlineData("tab\tname", "Operator", null, "name must be 1 to 64 characters")]
    [InlineData("ci", "Operator", 0, "expiresInDays must be 1 to 365")]
    [InlineData("ci", "Operator", 366, "expiresInDays must be 1 to 365")]
    public async Task Create_WithAnInvalidField_Returns400(string name, string role, int? days, string error)
    {
        using HttpResponseMessage response = await CreateAsync(Host.Client, name, role, days);

        Assert.Equal((HttpStatusCode.BadRequest, error), (response.StatusCode, await ErrorOf(response)));
    }

    [Fact]
    public async Task Create_WithANameOf65Characters_Returns400()
    {
        using HttpResponseMessage response = await CreateAsync(Host.Client, new string('n', 65), "Operator");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_ByAnOperatorForTheAdminRole_Returns400()
    {
        using HttpResponseMessage response = await CreateAsync(Host.ClientFor(Role.Operator), "ci", "Admin");

        Assert.Equal(
            (HttpStatusCode.BadRequest, "a token cannot have a higher role than yours"),
            (response.StatusCode, await ErrorOf(response)));
    }

    [Theory]
    [InlineData("GET", "/api/tokens")]
    [InlineData("POST", "/api/tokens")]
    [InlineData("DELETE", "/api/tokens/some-id")]
    public async Task TokenManagement_WithAToken_Returns403(string method, string path)
    {
        HttpClient token = TokenClient(await SecretAsync(Host.Client, "Admin"));
        using HttpRequestMessage request = new(new HttpMethod(method), path) { Content = JsonContent.Create(new { name = "x", role = "Operator" }) };

        using HttpResponseMessage response = await token.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/auth/sessions")]
    [InlineData("DELETE", "/api/auth/sessions/0011223344556677")]
    [InlineData("POST", "/api/auth/sessions/revoke-others")]
    [InlineData("GET", "/api/users")]
    [InlineData("POST", "/api/users")]
    [InlineData("PUT", "/api/users/some-id")]
    [InlineData("POST", "/api/users/some-id/reset-password")]
    [InlineData("DELETE", "/api/users/some-id")]
    [InlineData("GET", "/api/backup")]
    [InlineData("GET", "/api/backup/scheduled")]
    [InlineData("POST", "/api/restore")]
    [InlineData("GET", "/api/settings/webhooks")]
    [InlineData("POST", "/api/settings/webhooks")]
    [InlineData("PUT", "/api/settings/webhooks/some-id")]
    [InlineData("DELETE", "/api/settings/webhooks/some-id")]
    [InlineData("POST", "/api/settings/webhooks/some-id/test")]
    [InlineData("POST", "/api/links")]
    [InlineData("GET", "/api/links/some-id")]
    [InlineData("DELETE", "/api/links/some-id")]
    [InlineData("DELETE", "/api/accounts/someone")]
    public async Task BrowserOnlyRoutes_WithAnAdminToken_Return403(string method, string path)
    {
        HttpClient token = TokenClient(await SecretAsync(Host.Client, "Admin"));
        using HttpRequestMessage request = new(new HttpMethod(method), path) { Content = JsonContent.Create(new { username = "intruder", role = "Admin" }) };

        using HttpResponseMessage response = await token.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(Host.Users.FindByUsername("intruder"));
    }

    [Fact]
    public async Task ChangePassword_WithAToken_Returns403AndKeepsThePassword()
    {
        HttpClient token = TokenClient(await SecretAsync(Host.Client, "Admin"));

        using HttpResponseMessage response = await token.PostAsJsonAsync(
            new Uri("/api/auth/password", UriKind.Relative),
            new { currentPassword = ApiHost.Password, newPassword = "a-brand-new-password" });

        Assert.Equal(
            (HttpStatusCode.Forbidden, "an API token cannot change a password", ApiHost.PasswordHash),
            (response.StatusCode, await ErrorOf(response), Host.Users.FindById(Host.Admin.Id)?.PasswordHash));
    }

    public static TheoryData<string> CredentialChanges() => ["reset", "role", "delete", "own password"];

    [Theory]
    [MemberData(nameof(CredentialChanges))]
    public async Task Token_AfterItsOwnersCredentialsChange_Returns401(string change)
    {
        (HttpClient owner, UserRecord user) = SignedInAs(Role.Operator);
        HttpClient token = TokenClient(await SecretAsync(owner, "Operator"));

        using HttpResponseMessage changed = change switch
        {
            "reset" => await Host.Client.PostAsync(new Uri($"/api/users/{user.Id}/reset-password", UriKind.Relative), null),
            "role" => await Host.Client.PutAsJsonAsync(new Uri($"/api/users/{user.Id}", UriKind.Relative), new { role = "Admin" }),
            "delete" => await Host.Client.DeleteAsync(new Uri($"/api/users/{user.Id}", UriKind.Relative)),
            _ => await owner.PostAsJsonAsync(
                new Uri("/api/auth/password", UriKind.Relative),
                new { currentPassword = ApiHost.Password, newPassword = "a-brand-new-password" }),
        };
        using HttpResponseMessage response = await token.GetAsync(Accounts);

        Assert.True(changed.IsSuccessStatusCode, change);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task List_ByAnOperator_ShowsOnlyTheirOwn_AndByAnAdmin_ShowsAll()
    {
        (HttpClient owner, UserRecord user) = SignedInAs(Role.Operator);
        await SecretAsync(owner, "Operator");
        await SecretAsync(Host.Client, "Admin");

        JsonElement mine = await Host.Client.GetFromJsonAsync<JsonElement>(Tokens);
        JsonElement theirs = await owner.GetFromJsonAsync<JsonElement>(Tokens);

        Assert.Equal(2, mine.GetArrayLength());
        Assert.Equal(
            [(user.Id, user.Username)],
            theirs.EnumerateArray().Select(token => (token.GetProperty("userId").GetString(), token.GetProperty("username").GetString())));
    }

    [Fact]
    public async Task Revoke_OwnToken_EndsIt()
    {
        (HttpClient owner, _) = SignedInAs(Role.Operator);
        (string secret, string id) = await CreatedAsync(owner);

        using HttpResponseMessage revoked = await owner.DeleteAsync(new Uri($"/api/tokens/{id}", UriKind.Relative));
        using HttpResponseMessage response = await TokenClient(secret).GetAsync(Accounts);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Unauthorized), (revoked.StatusCode, response.StatusCode));
    }

    [Fact]
    public async Task Revoke_AnotherUsersToken_ByAnOperator_Returns404_AndByAnAdmin_EndsIt()
    {
        (HttpClient owner, _) = SignedInAs(Role.Operator);
        (string secret, string id) = await CreatedAsync(owner);
        Uri path = new($"/api/tokens/{id}", UriKind.Relative);

        using HttpResponseMessage byOperator = await Host.ClientFor(Role.Operator).DeleteAsync(path);
        using HttpResponseMessage stillWorks = await TokenClient(secret).GetAsync(Accounts);
        using HttpResponseMessage byAdmin = await Host.Client.DeleteAsync(path);
        using HttpResponseMessage ended = await TokenClient(secret).GetAsync(Accounts);

        Assert.Equal(
            (HttpStatusCode.NotFound, HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.Unauthorized),
            (byOperator.StatusCode, stillWorks.StatusCode, byAdmin.StatusCode, ended.StatusCode));
    }

    [Fact]
    public async Task Request_WithASessionAndAToken_Returns400()
    {
        string secret = await SecretAsync(Host.Client, "Admin");
        using HttpRequestMessage request = new(HttpMethod.Get, Accounts);
        request.Headers.Add(SessionAuthenticationHandler.ApiTokenHeader, secret);

        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        Assert.Equal(
            (HttpStatusCode.BadRequest, "send a session or an API token, not both"),
            (response.StatusCode, await ErrorOf(response)));
    }

    [Theory]
    [InlineData("/api/accounts?access_token={0}")]
    [InlineData("/api/accounts?token={0}")]
    public async Task Token_InTheQuery_IsIgnored(string path)
    {
        string secret = await SecretAsync(Host.Client, "Admin");

        using HttpResponseMessage response = await Host.Anonymous().GetAsync(new Uri(string.Format(System.Globalization.CultureInfo.InvariantCulture, path, secret), UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("prs_unknown")]
    [InlineData("not-a-token")]
    public async Task Token_Unknown_Returns401(string secret)
    {
        using HttpResponseMessage response = await TokenClient(secret).GetAsync(Accounts);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Token_PastTheFreeFailuresOfItsClient_AsksToWait_WhileAnotherClientGetsIn()
    {
        string secret = await SecretAsync(Host.Client, "Admin");
        for (int attempt = 0; attempt < LoginThrottle.FreeFailuresPerClient; attempt++)
        {
            using HttpResponseMessage failed = await TokenClient("prs_wrong", ClientA).GetAsync(Accounts);
        }

        using HttpResponseMessage slowed = await TokenClient(secret, ClientA).GetAsync(Accounts);
        using HttpResponseMessage other = await TokenClient(secret, ClientB).GetAsync(Accounts);

        Assert.Equal((HttpStatusCode.TooManyRequests, HttpStatusCode.OK), (slowed.StatusCode, other.StatusCode));
        Assert.Equal(SessionAuthenticationHandler.TooManyTokenAttempts, await ErrorOf(slowed));
        Assert.Equal(TimeSpan.FromSeconds(1), slowed.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task Token_ListsItsLastUse()
    {
        (string secret, _) = await CreatedAsync(Host.Client);
        using HttpResponseMessage used = await TokenClient(secret).GetAsync(Accounts);

        JsonElement listed = (await Host.Client.GetFromJsonAsync<JsonElement>(Tokens))[0];

        Assert.Equal(JsonValueKind.String, listed.GetProperty("lastUsedAt").ValueKind);
    }

    [Fact]
    public async Task Stream_WithAToken_SendsTheAccountList()
    {
        HttpClient token = TokenClient(await SecretAsync(Host.Client, "Operator"));
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        using HttpResponseMessage response = await token.GetAsync(new Uri("/api/accounts/stream", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync(timeout.Token));

        Assert.StartsWith("data: ", await reader.ReadLineAsync(timeout.Token), StringComparison.Ordinal);
    }

    private static TimeSpan LifetimeOf(JsonElement token) =>
        token.GetProperty("expiresAt").GetDateTimeOffset() - token.GetProperty("createdAt").GetDateTimeOffset();

    private (HttpClient Client, UserRecord User) SignedInAs(Role role)
    {
        int count = Host.Users.GetAll().Count;
        HttpClient client = Host.ClientFor(role);
        return (client, Host.Users.FindByUsername($"{role}-{count + 1}") ?? throw new InvalidOperationException("user not added"));
    }

    private HttpClient TokenClient(string secret, string client = ClientA)
    {
        HttpClient http = Host.Anonymous();
        http.DefaultRequestHeaders.Add(SessionAuthenticationHandler.ApiTokenHeader, secret);
        http.DefaultRequestHeaders.Add(AuthEndpoints.ClientAddressHeader, client);
        return http;
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, string name, string role, int? expiresInDays = null) =>
        client.PostAsJsonAsync(Tokens, new { name, role, expiresInDays });

    private static async Task<string> SecretAsync(HttpClient client, string role) =>
        (await CreatedAsync(client, role)).Secret;

    private static async Task<(string Secret, string Id)> CreatedAsync(HttpClient client, string role = "Operator")
    {
        using HttpResponseMessage response = await CreateAsync(client, "script", role);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (
            body.GetProperty("token").GetString() ?? throw new InvalidOperationException("no token"),
            body.GetProperty("apiToken").GetProperty("id").GetString() ?? throw new InvalidOperationException("no id"));
    }
}
