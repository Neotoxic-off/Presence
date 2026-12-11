using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.RateLimiting;
using Presence.Api;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The admin key opens a session; every other /api call needs a live session
/// token, and wrong keys are limited per client under an overall ceiling.
/// </summary>
public sealed class AdminKeyAuthTests : IAsyncLifetime
{
    private const string ClientA = "192.168.1.10";
    private const string ClientB = "192.168.1.20";

    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync() => _host = await ApiHost.StartAsync();

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("                ", false)]
    [InlineData("fifteen-chars-x", false)]
    [InlineData("sixteen-chars-xx", true)]
    [InlineData(AuthEndpoints.ExamplePlaceholderKey, false)]
    public void IsUsableKey_RequiresSixteenCharactersAndNotThePlaceholder(string? adminKey, bool expected)
    {
        Assert.Equal(expected, AuthEndpoints.IsUsableKey(adminKey));
    }

    [Fact]
    public async Task Login_WithRightKey_ReturnsATokenThatOpensTheApi()
    {
        string token = await LoginForTokenAsync();

        using HttpResponseMessage response = await GetAccountsAsync(token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-session-token")]
    [InlineData(ApiHost.AdminKey)]
    public async Task Api_WithoutALiveSession_Returns401(string? token)
    {
        using HttpResponseMessage response = await GetAccountsAsync(token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logout_RevokesTheSession()
    {
        string token = await LoginForTokenAsync();
        using HttpRequestMessage logout = new(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Add(AuthEndpoints.SessionHeader, token);
        using HttpResponseMessage loggedOut = await Host.Client.SendAsync(logout);

        using HttpResponseMessage response = await GetAccountsAsync(token);

        Assert.Equal(HttpStatusCode.NoContent, loggedOut.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("wrong-key-0123456789")]
    [InlineData(ApiHost.AdminKey + "x")]
    [InlineData("")]
    public async Task Login_WithWrongKey_Returns401(string key)
    {
        using HttpResponseMessage response = await LoginAsync(key, ClientA);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WrongKey_SpendsTheClientsLastAttempt()
    {
        using RateLimitLease almostSpent = Host.FailedLogins.AttemptAcquire(ClientA, AuthEndpoints.MaxFailedLoginsPerClient - 1);
        using HttpResponseMessage wrong = await LoginAsync("wrong-key-0123456789", ClientA);

        using HttpResponseMessage response = await LoginAsync(ApiHost.AdminKey, ClientA);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Login_WhenClientIsLockedOut_Returns429EvenWithRightKey()
    {
        using RateLimitLease spent = Host.FailedLogins.AttemptAcquire(ClientA, AuthEndpoints.MaxFailedLoginsPerClient);

        using HttpResponseMessage response = await LoginAsync(ApiHost.AdminKey, ClientA);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Login_WhenAnotherClientIsLockedOut_StillWorks()
    {
        using RateLimitLease spent = Host.FailedLogins.AttemptAcquire(ClientA, AuthEndpoints.MaxFailedLoginsPerClient);

        using HttpResponseMessage response = await LoginAsync(ApiHost.AdminKey, ClientB);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Login_WhenOverallCeilingIsReached_Returns429ForEveryClient()
    {
        using RateLimitLease spentA = Host.FailedLogins.AttemptAcquire(ClientA, AuthEndpoints.MaxFailedLoginsPerClient);
        using RateLimitLease spentB = Host.FailedLogins.AttemptAcquire(ClientB, AuthEndpoints.MaxFailedLoginsPerClient);

        using HttpResponseMessage response = await LoginAsync(ApiHost.AdminKey, "192.168.1.30");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Login_WhileLockedOut_KeepsExistingSessionsWorking()
    {
        using RateLimitLease spent = Host.FailedLogins.AttemptAcquire(ClientA, AuthEndpoints.MaxFailedLoginsPerClient);

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/accounts", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Backup_LeavesOutTheSecretsKeyAndSessions()
    {
        await File.WriteAllTextAsync(Path.Combine(Host.DataDirectory, "secrets.key"), "key");

        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));

        using ZipArchive archive = new(new MemoryStream(zip));
        Assert.DoesNotContain(archive.Entries, entry => entry.Name is "secrets.key" or "sessions.json");
    }

    private async Task<string> LoginForTokenAsync()
    {
        using HttpResponseMessage response = await LoginAsync(ApiHost.AdminKey, ClientA);
        JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>();
        return result.GetProperty("token").GetString() ?? throw new InvalidOperationException("login returned no token");
    }

    private async Task<HttpResponseMessage> LoginAsync(string key, string clientAddress)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/auth/login");
        request.Headers.Add(AuthEndpoints.AdminKeyHeader, key);
        request.Headers.Add(AuthEndpoints.ClientAddressHeader, clientAddress);
        using HttpClient anonymous = new() { BaseAddress = Host.Client.BaseAddress };
        return await anonymous.SendAsync(request);
    }

    private async Task<HttpResponseMessage> GetAccountsAsync(string? token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/accounts");
        if (token is not null)
        {
            request.Headers.Add(AuthEndpoints.SessionHeader, token);
        }

        using HttpClient anonymous = new() { BaseAddress = Host.Client.BaseAddress };
        return await anonymous.SendAsync(request);
    }
}
