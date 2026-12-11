using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Game search, the browsable catalog and the artwork proxy, on real Kestrel
/// with Steam, SteamSpy and the CDN answered by a stub.
/// </summary>
public sealed class AppEndpointsTests : IAsyncLifetime
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private readonly StubHttp _http = new();
    private readonly FakeAvatars _avatars = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync() =>
        _host = await ApiHost.StartAsync(
            _http,
            services => services.AddSingleton<IAvatarHashSource>(_avatars));

    public async Task DisposeAsync() => await Host.DisposeAsync();

    [Theory]
    [InlineData("")]
    [InlineData("%20%20")]
    public async Task Search_WithoutAQuery_Returns400(string query)
    {
        HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/apps/search?query={query}", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("query is required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_ReturnsOnlyAppsFromTheStore()
    {
        _http.Respond = Routes.By(("storesearch", Routes.Json(
            """{"items":[{"id":1,"name":"Game","type":"app"},{"id":2,"name":"Pack","type":"sub"},{"id":3,"name":"Untyped"}]}""")));

        JsonElement results = await Host.Client.GetFromJsonAsync<JsonElement>("/api/apps/search?query= portal 2 ");

        Assert.Equal("""[{"appId":1,"name":"Game"},{"appId":3,"name":"Untyped"}]""", results.GetRawText());
        Assert.Contains(_http.Requests, request => request.Uri?.Query.StartsWith("?term=portal%202&", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>rate limited</html>")]
    public async Task Search_WhenTheStoreFailsOrAnswersGarbage_Returns502(HttpStatusCode status, string body)
    {
        _http.Respond = Routes.By(("storesearch", () => StubHttp.Json(body, status)));

        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/apps/search?query=portal", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("Steam store search unreachable", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", 0, 60)]
    [InlineData("?page=-3&pageSize=0", 0, 1)]
    [InlineData("?page=2&pageSize=1000", 2, 100)]
    public async Task Catalog_ClampsPagingIntoRange(string queryString, int expectedPage, int expectedPageSize)
    {
        _http.Respond = Routes.By(("request=all&page=0", Routes.Json("""{"10":{"appid":10,"name":"Ten"}}""")));

        CatalogPage? page = await Host.Client.GetFromJsonAsync<CatalogPage>($"/api/apps/catalog{queryString}");

        Assert.Equal((1, expectedPage, expectedPageSize), (page?.Total, page?.Page, page?.PageSize));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>oops</html>")]
    [InlineData(HttpStatusCode.OK, "[]")]
    public async Task Catalog_WhenSteamSpyFailsOrAnswersGarbage_Returns502(HttpStatusCode status, string body)
    {
        _http.Respond = Routes.By(("request=all&page=0", () => StubHttp.Json(body, status)));

        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/apps/catalog", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("Steam app list unreachable", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_WithANumericQuery_AnswersWithoutCallingSteam()
    {
        CatalogPage? page = await Host.Client.GetFromJsonAsync<CatalogPage>("/api/apps/catalog?query=440");

        Assert.Equal([new CatalogEntry(440, "440")], page?.Items);
        Assert.Empty(_http.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Image_ForAnInvalidAppId_Returns404WithoutCallingTheCdn(long appId)
    {
        HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/apps/{appId}/image", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_http.Requests);
    }

    [Theory]
    [InlineData("", "570.jpg", "header.jpg")]
    [InlineData("?variant=PORTRAIT", "570_portrait.jpg", "library_600x900_2x.jpg")]
    [InlineData("?variant=hero", "570_hero.jpg", "header.jpg")]
    [InlineData("?variant=unknown", "570.jpg", "header.jpg")]
    public async Task Image_FallsBackToTheNextArtworkAndCachesIt(string variant, string file, string servedFrom)
    {
        _http.Respond = Routes.By(
            ("capsule_231x87", Routes.Fail()),
            ("library_600x900.jpg", Routes.Status(HttpStatusCode.NotFound)),
            (servedFrom, Routes.Jpeg(Jpeg)));

        HttpResponseMessage first = await Host.Client.GetAsync(new Uri($"/api/apps/570/image{variant}", UriKind.RelativeOrAbsolute));
        int requestsAfterFirst = _http.Requests.Count;
        HttpResponseMessage second = await Host.Client.GetAsync(new Uri($"/api/apps/570/image{variant}", UriKind.RelativeOrAbsolute));

        Assert.Equal(Jpeg, await first.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/jpeg", first.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=604800, immutable", first.Headers.CacheControl?.ToString());
        Assert.Equal(Jpeg, await second.Content.ReadAsByteArrayAsync());
        Assert.Equal(requestsAfterFirst, _http.Requests.Count);
        Assert.True(File.Exists(Path.Combine(Host.DataDirectory, "images", file)));
    }

    [Fact]
    public async Task Image_HeroWithoutLibraryHero_FallsBackToTheHeader()
    {
        _http.Respond = Routes.By(
            ("library_hero.jpg", Routes.Status(HttpStatusCode.NotFound)),
            ("header.jpg", Routes.Jpeg(Jpeg)));

        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/apps/570/image?variant=hero", UriKind.RelativeOrAbsolute));

        Assert.Equal(Jpeg, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, Routes.Count(_http, "library_hero.jpg"));
        Assert.True(File.Exists(Path.Combine(Host.DataDirectory, "images", "570_hero.jpg")));
    }

    [Fact]
    public async Task Image_WhenNoArtworkExists_Returns404CachedForADay()
    {
        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/apps/570/image", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("public, max-age=86400", response.Headers.CacheControl?.ToString());
        Assert.Equal(4, _http.Requests.Count);
    }

    [Theory]
    [InlineData("abc.png")]
    [InlineData(".jpg")]
    [InlineData("a..b.jpg")]
    [InlineData("bad%20name.jpg")]
    [InlineData("semi;colon.jpg")]
    public async Task AchievementIcon_WithAnUnsafeName_Returns404WithoutCallingTheCdn(string icon)
    {
        HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/apps/570/achievement/{icon}", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task AchievementIcon_WithANameTooLong_Returns404()
    {
        string icon = new string('a', 125) + ".jpg";

        HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/apps/570/achievement/{icon}", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AchievementIcon_DownloadsOnceThenServesTheCache()
    {
        string icon = new string('a', 124) + ".jpg";
        _http.Respond = Routes.By(($"/apps/570/{icon}", Routes.Jpeg(Jpeg)));

        await Host.Client.GetAsync(new Uri($"/api/apps/570/achievement/{icon}", UriKind.RelativeOrAbsolute));
        HttpResponseMessage cached = await Host.Client.GetAsync(new Uri($"/api/apps/570/achievement/{icon}", UriKind.RelativeOrAbsolute));

        Assert.Equal(Jpeg, await cached.Content.ReadAsByteArrayAsync());
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task AchievementIcon_WhenTheCdnFails_Returns404CachedForADay()
    {
        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/apps/570/achievement/0123abcd.jpg", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("public, max-age=86400", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Avatar_ForAnUnknownPlayerWithNoCache_Returns404()
    {
        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/players/alice/avatar", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Avatar_DownloadsOncePerHash()
    {
        _avatars.Hashes["alice"] = "abc123";
        _http.Respond = Routes.By(("abc123_full.jpg", Routes.Jpeg(Jpeg)));

        await Host.Client.GetAsync(new Uri("/api/players/alice/avatar", UriKind.RelativeOrAbsolute));
        HttpResponseMessage second = await Host.Client.GetAsync(new Uri("/api/players/alice/avatar", UriKind.RelativeOrAbsolute));

        Assert.Equal(Jpeg, await second.Content.ReadAsByteArrayAsync());
        Assert.Equal("public, max-age=3600", second.Headers.CacheControl?.ToString());
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Avatar_WhenTheHashChangesAndTheCdnFails_KeepsServingTheCachedImage()
    {
        _avatars.Hashes["alice"] = "old";
        _http.Respond = Routes.By(("old_full.jpg", Routes.Jpeg(Jpeg)));
        await Host.Client.GetAsync(new Uri("/api/players/alice/avatar", UriKind.RelativeOrAbsolute));
        _avatars.Hashes["alice"] = "new";

        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/players/alice/avatar", UriKind.RelativeOrAbsolute));

        Assert.Equal(Jpeg, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(2, _http.Requests.Count);
    }

    [Fact]
    public async Task Avatar_WithAHashButNoImageAnywhere_Returns404()
    {
        _avatars.Hashes["alice"] = "abc123";

        HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/players/alice/avatar", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed class FakeAvatars : IAvatarHashSource
    {
        public Dictionary<string, string> Hashes { get; } = [];

        public string? GetAvatarHash(string username) => Hashes.GetValueOrDefault(username);
    }
}
