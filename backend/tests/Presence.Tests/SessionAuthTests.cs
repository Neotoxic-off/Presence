using System.Net;
using Presence.Api;
using Xunit;

namespace Presence.Tests;

/// <summary>What the session gate leaves open, what it answers, and how it groups clients without an address.</summary>
public sealed class SessionAuthTests : ApiTest
{
    [Fact]
    public async Task Request_OutsideTheApi_IsNotGated()
    {
        using HttpResponseMessage response = await SendAnonymousAsync(HttpMethod.Get, "/not-the-api");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Api_WithoutASession_AnswersSignInFirst()
    {
        using HttpResponseMessage response = await SendAnonymousAsync(HttpMethod.Get, "/api/events");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("sign in first", await ErrorOf(response));
    }

    [Fact]
    public async Task Api_WithAnEmptySessionHeader_Returns401()
    {
        using HttpResponseMessage response = await SendAnonymousAsync(HttpMethod.Get, "/api/events", session: "");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/auth/login")]
    [InlineData("/API/AUTH/LOGIN")]
    public async Task Login_IsReachableWithoutASessionInAnyCase(string path)
    {
        using HttpResponseMessage response = await SendAnonymousAsync(HttpMethod.Post, path, adminKey: "wrong-key-0123456789");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid admin key", await ErrorOf(response));
    }

    [Fact]
    public async Task Login_WithoutAKeyHeader_Returns401()
    {
        using HttpResponseMessage response = await SendAnonymousAsync(HttpMethod.Post, "/api/auth/login");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_FromClientsWithoutAValidAddress_SharesOneBudget()
    {
        await Task.WhenAll(Enumerable.Range(0, AuthEndpoints.MaxFailedLoginsPerClient).Select(index =>
            FailedLoginAsync($"not-an-ip-{index}")));

        using HttpResponseMessage response = await SendAnonymousAsync(
            HttpMethod.Post, "/api/auth/login", adminKey: ApiHost.AdminKey, clientAddress: "still-not-an-ip");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("too many failed sign-in attempts, retry in a minute", await ErrorOf(response));
    }

    private async Task FailedLoginAsync(string clientAddress)
    {
        using HttpResponseMessage response = await SendAnonymousAsync(
            HttpMethod.Post, "/api/auth/login", adminKey: "wrong-key-0123456789", clientAddress: clientAddress);
    }

    private async Task<HttpResponseMessage> SendAnonymousAsync(
        HttpMethod method,
        string path,
        string? adminKey = null,
        string? clientAddress = null,
        string? session = null)
    {
        using HttpRequestMessage request = new(method, path);
        AddHeader(request, AuthEndpoints.AdminKeyHeader, adminKey);
        AddHeader(request, AuthEndpoints.ClientAddressHeader, clientAddress);
        AddHeader(request, AuthEndpoints.SessionHeader, session);
        using HttpClient anonymous = new() { BaseAddress = Host.Client.BaseAddress };
        return await anonymous.SendAsync(request);
    }

    private static void AddHeader(HttpRequestMessage request, string name, string? value) =>
        request.Headers.TryAddWithoutValidation(name, value is null ? [] : [value]);
}
