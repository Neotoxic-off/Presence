using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Presence.Accounts;
using Presence.Api;
using Presence.Security;
using Presence.Users;
using Xunit;

namespace Presence.Tests;

/// <summary>The audit trail over HTTP: every write and sign-in, never a secret, read by admins only.</summary>
public sealed class AuditEndpointsTests : ApiTest
{
    private const string Client = "203.0.113.10";

    private static readonly Uri MarkRead = new("/api/notifications/read", UriKind.Relative);

    [Fact]
    public async Task Write_WithASession_RecordsWhoHowWhatAndTheResult()
    {
        using HttpRequestMessage request = new(HttpMethod.Post, MarkRead) { Content = JsonContent.Create(new { upTo = 0 }) };
        request.Headers.Add(AuthEndpoints.ClientAddressHeader, Client);
        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        JsonElement entry = Assert.Single(await EntriesAsync());

        Assert.Equal(
            (Host.Admin.Id, "Admin-1", "Admin", "session", "POST", "/api/notifications/read", (int)response.StatusCode, Client),
            (Text(entry, "userId"), Text(entry, "username"), Text(entry, "role"), Text(entry, "via"), Text(entry, "method"),
                Text(entry, "route"), entry.GetProperty("status").GetInt32(), Text(entry, "client")));
    }

    [Fact]
    public async Task Write_WithAToken_RecordsTheTokenAsVia()
    {
        using HttpResponseMessage created = await Host.Client.PostAsJsonAsync(new Uri("/api/tokens", UriKind.Relative), new { name = "ci", role = "Operator" });
        JsonElement body = await JsonOf(created);
        HttpClient token = Host.Anonymous();
        token.DefaultRequestHeaders.Add(SessionAuthenticationHandler.ApiTokenHeader, Text(body, "token"));

        using HttpResponseMessage response = await token.PostAsJsonAsync(MarkRead, new { upTo = 0 });

        JsonElement entry = (await EntriesAsync())[0];
        Assert.Equal(
            ($"token:{Text(body.GetProperty("apiToken"), "id")}", "Operator", "unknown"),
            (Text(entry, "via"), Text(entry, "role"), Text(entry, "client")));
    }

    [Fact]
    public async Task Write_RefusedForTheRole_IsRecordedWithItsStatus()
    {
        HttpClient visitor = Host.ClientFor(Role.Visitor);

        using HttpResponseMessage response = await visitor.PostAsJsonAsync(new Uri("/api/users", UriKind.Relative), new { username = "x", role = "Admin" });

        JsonElement entry = Assert.Single(await EntriesAsync());
        Assert.Equal(
            (HttpStatusCode.Forbidden, "Visitor", "/api/users/", 403),
            (response.StatusCode, Text(entry, "role"), Text(entry, "route"), entry.GetProperty("status").GetInt32()));
    }

    [Fact]
    public async Task Write_WithAnUnknownToken_IsRecordedAs401FromUnknown()
    {
        HttpClient token = Host.Anonymous();
        token.DefaultRequestHeaders.Add(SessionAuthenticationHandler.ApiTokenHeader, "prs_unknown");

        using HttpResponseMessage response = await token.PostAsJsonAsync(MarkRead, new { upTo = 0 });

        JsonElement entry = Assert.Single(await EntriesAsync());
        Assert.Equal(
            (AuditEndpoints.Unknown, 401),
            (Text(entry, "userId"), entry.GetProperty("status").GetInt32()));
    }

    [Fact]
    public async Task Write_SlowedByTheTokenThrottle_IsRecordedAs429()
    {
        HttpClient token = Host.Anonymous();
        token.DefaultRequestHeaders.Add(SessionAuthenticationHandler.ApiTokenHeader, "prs_unknown");
        token.DefaultRequestHeaders.Add(AuthEndpoints.ClientAddressHeader, Client);
        for (int attempt = 0; attempt < LoginThrottle.FreeFailuresPerClient; attempt++)
        {
            using HttpResponseMessage failed = await token.PostAsJsonAsync(MarkRead, new { upTo = 0 });
        }

        using HttpResponseMessage response = await token.PostAsJsonAsync(MarkRead, new { upTo = 0 });

        Assert.Equal(
            (HttpStatusCode.TooManyRequests, 429),
            (response.StatusCode, (await EntriesAsync())[0].GetProperty("status").GetInt32()));
    }

    [Fact]
    public async Task Read_IsNotRecorded()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts", UriKind.Relative));

        Assert.Empty(await EntriesAsync());
    }

    [Theory]
    [InlineData("Admin-1", ApiHost.Password, 200)]
    [InlineData("Admin-1", "wrong-password-123", 401)]
    public async Task SignIn_ForAnExistingName_RecordsTheUserAndTheResult(string username, string password, int status)
    {
        using HttpResponseMessage response = await Host.Anonymous().PostAsJsonAsync(new Uri("/api/auth/login", UriKind.Relative), new { username, password });

        JsonElement entry = Assert.Single(await EntriesAsync());
        Assert.Equal(
            (Host.Admin.Id, "Admin-1", AuditEndpoints.ViaPassword, "/api/auth/login", status),
            (Text(entry, "userId"), Text(entry, "username"), Text(entry, "via"), Text(entry, "route"), entry.GetProperty("status").GetInt32()));
    }

    [Fact]
    public async Task SignIn_ForAnUnknownName_RecordsUnknown_NeverTheTypedName()
    {
        using HttpResponseMessage response = await Host.Anonymous().PostAsJsonAsync(
            new Uri("/api/auth/login", UriKind.Relative), new { username = "typed-by-mistake", password = "wrong-password-123" });

        JsonElement entry = Assert.Single(await EntriesAsync());
        Assert.Equal((AuditEndpoints.Unknown, AuditEndpoints.Unknown, 401), (Text(entry, "userId"), Text(entry, "username"), entry.GetProperty("status").GetInt32()));
        Assert.DoesNotContain("typed-by-mistake", await AuditFileAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_OnAnAccount_RecordsTheAccount_AndTheFilterKeepsOnlyIt()
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "alice" });
        using HttpResponseMessage alice = await Host.Client.PostAsync(new Uri("/api/accounts/alice/pause", UriKind.Relative), null);
        using HttpResponseMessage other = await Host.Client.PostAsJsonAsync(MarkRead, new { upTo = 0 });

        JsonElement entry = Assert.Single(await EntriesAsync("?account=Alice"));

        Assert.Equal(("alice", "/api/accounts/{username}/pause"), (Text(entry, "account"), Text(entry, "route")));
    }

    [Fact]
    public async Task Write_OnAUser_RecordsItsId_AndTheUserFilterKeepsOnlyTheActors()
    {
        HttpClient operatorClient = Host.ClientFor(Role.Operator);
        UserRecord operatorUser = Host.Users.FindByUsername("Operator-2") ?? throw new InvalidOperationException("no operator");
        using HttpResponseMessage byOperator = await operatorClient.PostAsJsonAsync(MarkRead, new { upTo = 0 });
        using HttpResponseMessage byAdmin = await Host.Client.DeleteAsync(new Uri($"/api/users/{operatorUser.Id}", UriKind.Relative));

        JsonElement deletion = Assert.Single(await EntriesAsync($"?user={Host.Admin.Id}"));
        JsonElement operatorWrite = Assert.Single(await EntriesAsync($"?user={operatorUser.Id}"));

        Assert.Equal(
            (operatorUser.Id, "/api/users/{id}", "Operator"),
            (Text(deletion, "target"), Text(deletion, "route"), Text(operatorWrite, "role")));
    }

    [Theory]
    [InlineData("/api/users", """{"username":"newcomer","role":"Operator"}""", "newcomer")]
    [InlineData("/api/tokens", """{"name":"ci","role":"Operator"}""", "ci")]
    [InlineData("/api/links", """{"username":"nobody"}""", "nobody")]
    public async Task Write_NamingItsTargetInTheBody_RecordsThatName(string path, string body, string name)
    {
        using StringContent content = new(body, System.Text.Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri(path, UriKind.Relative), content);

        JsonElement entry = Assert.Single(await EntriesAsync());

        Assert.Equal((path, name), (Text(entry, "route").TrimEnd('/'), Text(entry, "targetName")));
    }

    [Fact]
    public async Task Write_OnAUser_RecordsItsName_EvenOnceDeleted()
    {
        Host.ClientFor(Role.Operator);
        UserRecord operatorUser = Host.Users.FindByUsername("Operator-2") ?? throw new InvalidOperationException("no operator");
        Uri userUri = new($"/api/users/{operatorUser.Id}", UriKind.Relative);
        using HttpResponseMessage roleChange = await Host.Client.PutAsJsonAsync(userUri, new { role = "Visitor" });
        using HttpResponseMessage deletion = await Host.Client.DeleteAsync(userUri);

        List<JsonElement> entries = await EntriesAsync();

        Assert.Equal(
            [("DELETE", "Operator-2"), ("PUT", "Operator-2")],
            entries.Select(entry => (Text(entry, "method"), Text(entry, "targetName"))));
    }

    [Fact]
    public async Task Write_WithoutANamedTarget_RecordsNoName()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(MarkRead, new { upTo = 0 });

        JsonElement entry = Assert.Single(await EntriesAsync());

        Assert.Equal(JsonValueKind.Null, entry.GetProperty("targetName").ValueKind);
    }

    [Fact]
    public async Task Writes_ThatReturnSecrets_LeaveNoneInTheTrail()
    {
        using HttpResponseMessage user = await Host.Client.PostAsJsonAsync(new Uri("/api/users", UriKind.Relative), new { username = "newcomer", role = "Operator" });
        using HttpResponseMessage token = await Host.Client.PostAsJsonAsync(new Uri("/api/tokens", UriKind.Relative), new { name = "ci", role = "Operator" });
        string temporary = Text(await JsonOf(user), "temporaryPassword");
        string secret = Text(await JsonOf(token), "token");

        string file = await AuditFileAsync();

        Assert.Equal(2, (await EntriesAsync()).Count);
        Assert.DoesNotContain(temporary, file, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, file, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?page=201")]
    public async Task Read_WithAPageOutOfRange_Returns400(string query)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/audit{query}", UriKind.Relative));

        Assert.Equal((HttpStatusCode.BadRequest, "page must be 1 to 200"), (response.StatusCode, await ErrorOf(response)));
    }

    private static string Text(JsonElement element, string name) =>
        element.GetProperty(name).GetString() ?? throw new InvalidOperationException($"no {name}");

    private async Task<List<JsonElement>> EntriesAsync(string query = "")
    {
        JsonElement page = await Host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/audit{query}", UriKind.Relative));
        return [.. page.GetProperty("entries").EnumerateArray()];
    }

    private Task<string> AuditFileAsync() => File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "audit.json"));
}
