using System.Net;
using System.Text;
using Presence.Accounts;
using Presence.Security;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Defense in depth behind the admin key: a page open in the local browser must
/// not be able to send it a simple cross-origin write, while the frontend
/// proxy (a server-side fetch, no Origin) keeps working.
/// </summary>
public sealed class CrossOriginGuardTests : IAsyncLifetime
{
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync();
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730, AutoStart = false });
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("POST", null, null, false)]
    [InlineData("PUT", null, "same-origin", false)]
    [InlineData("DELETE", null, "none", false)]
    [InlineData("POST", "http://evil.example", null, true)]
    [InlineData("POST", "http://127.0.0.1:1011", "same-origin", true)]
    [InlineData("PATCH", "", null, true)]
    [InlineData("PUT", null, "cross-site", true)]
    [InlineData("DELETE", null, "same-site", true)]
    [InlineData("post", null, "cross-site", true)]
    [InlineData("GET", "http://evil.example", "cross-site", false)]
    [InlineData("HEAD", "http://evil.example", "cross-site", false)]
    [InlineData("OPTIONS", "http://evil.example", "cross-site", false)]
    public void IsBrowserWrite_flags_writes_carrying_a_browser_origin_signal(
        string method, string? origin, string? fetchSite, bool expected)
    {
        Assert.Equal(expected, CrossOriginGuard.IsBrowserWrite(method, origin, fetchSite));
    }

    [Theory]
    [InlineData("Origin", "http://evil.example", HttpStatusCode.Forbidden)]
    [InlineData("Sec-Fetch-Site", "cross-site", HttpStatusCode.Forbidden)]
    [InlineData("Sec-Fetch-Site", "same-origin", HttpStatusCode.OK)]
    [InlineData("Sec-Fetch-Site", "none", HttpStatusCode.OK)]
    public async Task Write_with_a_browser_header_is_refused_before_the_endpoint(
        string header, string value, HttpStatusCode expected)
    {
        using HttpRequestMessage request = Put("/api/accounts/alice", "{}");
        request.Headers.Add(header, value);

        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Proxied_write_without_browser_headers_passes()
    {
        using HttpRequestMessage request = Put("/api/accounts/alice", "{}");
        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Read_with_an_origin_passes()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/accounts");
        request.Headers.Add("Origin", "http://evil.example");

        using HttpResponseMessage response = await Host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("multipart/form-data; boundary=x")]
    public async Task Restore_refuses_a_body_that_is_not_a_zip(string contentType)
    {
        using StringContent body = new("not a zip", Encoding.UTF8);
        body.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/restore", UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Restore_with_a_zip_type_reaches_the_body_check()
    {
        using ByteArrayContent body = new([]);
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/restore", UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("expected a zip body", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private static HttpRequestMessage Put(string path, string json) =>
        new(HttpMethod.Put, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
