using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Presence.Api;
using Presence.Configuration;
using Presence.FreeGames;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The same-origin proxy for other stores' giveaway artwork, on real Kestrel:
/// only feed URLs on the allowlisted HTTPS host are fetched, only JPEG, PNG and
/// WebP bodies under the size cap are kept, and a kept image is served from disk.
/// </summary>
public sealed class GiveawayImageTests : IAsyncLifetime
{
    private const string Feed = "freeGamesPromotions";
    private const string Artwork = "EGST_Edition_Thumbnail";

    private static readonly byte[] Image = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private readonly StubHttp _http = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync() =>
        _host = await ApiHost.StartAsync(_http, services =>
        {
            services.AddSingleton<TimeProvider>(new InstantClock());
            // Named-client settings win over the host's defaults: route this one to the stub too.
            services.AddHttpClient(GiveawayImageCache.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(_http.CreateHandler);
        });

    public async Task DisposeAsync() => await Host.DisposeAsync();

    [Theory]
    [InlineData("image/jpeg", ".jpg")]
    [InlineData("image/png", ".png")]
    [InlineData("image/webp", ".webp")]
    public async Task Image_FromTheAllowlistedHost_IsCachedUnderItsTypeAndServed(string contentType, string extension)
    {
        string key = await LoadFeedAsync(Fixtures.Read("epic-current.json"), () => StubHttp.Bytes(Image, contentType));

        HttpResponseMessage response = await GetImageAsync(key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Image, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=604800, immutable", response.Headers.CacheControl?.ToString());
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
        Assert.True(File.Exists(Path.Combine(Host.DataDirectory, "images", "giveaways", HashedName(key) + extension)));
    }

    [Fact]
    public async Task Image_SecondRequest_IsServedFromTheCache()
    {
        string key = await LoadFeedAsync(Fixtures.Read("epic-current.json"), () => StubHttp.Bytes(Image, "image/jpeg"));

        await GetImageAsync(key);
        HttpResponseMessage second = await GetImageAsync(key);

        Assert.Equal(Image, await second.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, Routes.Count(_http, Artwork));
    }

    [Theory]
    [InlineData("https://evil.example.com")]
    [InlineData("http://cdn1.epicgames.com")]
    [InlineData("https://cdn1.epicgames.com:8443")]
    [InlineData("https://user@cdn1.epicgames.com")]
    public async Task Image_WithAFeedUrlOffTheAllowlist_IsRefusedWithoutARequest(string origin)
    {
        string feed = Fixtures.Read("epic-current.json").Replace("https://cdn1.epicgames.com", origin, StringComparison.Ordinal);
        string key = await LoadFeedAsync(feed, () => StubHttp.Bytes(Image, "image/jpeg"));

        HttpResponseMessage response = await GetImageAsync(key);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, Routes.Count(_http, Artwork));
    }

    [Fact]
    public void ProductionClient_DoesNotFollowRedirects()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddPresenceServices(PresenceOptions.FromLookup(_ => null), new SecretCipher("test-key", Logger.None));
        using ServiceProvider provider = services.BuildServiceProvider();

        HttpMessageHandler handler = provider.GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(GiveawayImageCache.HttpClientName);
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler ?? throw new InvalidOperationException("handler chain ends early");
        }

        HttpClientHandler primary = Assert.IsType<HttpClientHandler>(handler);
        Assert.False(primary.AllowAutoRedirect);
    }

    /// <summary>The stub never follows a 3xx; these rows check that whatever reaches the cache unfollowed is a miss.</summary>
    [Theory]
    [InlineData("text/html")]
    [InlineData("image/gif")]
    [InlineData("image/svg+xml")]
    [InlineData("redirect")]
    [InlineData("oversize")]
    [InlineData("oversize-without-length")]
    [InlineData("server-error")]
    public async Task Image_WithARefusedResponse_Returns404AndKeepsNothing(string answer)
    {
        string key = await LoadFeedAsync(Fixtures.Read("epic-current.json"), () => RefusedResponse(answer));

        HttpResponseMessage response = await GetImageAsync(key);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("public, max-age=86400", response.Headers.CacheControl?.ToString());
        string cache = Path.Combine(Host.DataDirectory, "images", "giveaways");
        Assert.True(!Directory.Exists(cache) || !Directory.EnumerateFiles(cache).Any());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?key=epic:unknown:0")]
    [InlineData("?key=https://cdn1.epicgames.com/offer/x.jpg")]
    public async Task Image_ForAKeyNotInTheFeed_Returns404WithoutARequest(string query)
    {
        await LoadFeedAsync(Fixtures.Read("epic-current.json"), () => StubHttp.Bytes(Image, "image/jpeg"));

        HttpResponseMessage response = await Host.Client.GetAsync(
            new Uri($"/api/free-games/other/image{query}", UriKind.RelativeOrAbsolute));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, Routes.Count(_http, Artwork));
    }

    private static HttpResponseMessage RefusedResponse(string answer) =>
        answer switch
        {
            "redirect" => new HttpResponseMessage(HttpStatusCode.Found)
            {
                Headers = { Location = new Uri("https://evil.example.com/image.jpg") },
            },
            "oversize" => StubHttp.Bytes(new byte[GiveawayImageCache.MaxImageBytes + 1], "image/jpeg"),
            "oversize-without-length" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new UnknownLengthContent(GiveawayImageCache.MaxImageBytes + 1, "image/jpeg"),
            },
            "server-error" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            _ => StubHttp.Bytes(Image, answer),
        };

    private static string HashedName(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>Serves <paramref name="feed"/> to the watcher, refreshes it and returns the giveaway's key.</summary>
    private async Task<string> LoadFeedAsync(string feed, Func<HttpResponseMessage> artwork)
    {
        _http.Respond = Routes.By((Feed, Routes.Json(feed)), (Artwork, artwork));
        await Host.Services.GetRequiredService<OtherStoresFreeGamesWatcher>().RefreshAsync(CancellationToken.None);

        StoreGiveaway[] giveaways = await Host.Client.GetFromJsonAsync<StoreGiveaway[]>("/api/free-games/other") ?? [];
        return Assert.Single(giveaways).Key;
    }

    private Task<HttpResponseMessage> GetImageAsync(string key) =>
        Host.Client.GetAsync(new Uri(
            $"/api/free-games/other/image?key={Uri.EscapeDataString(key)}", UriKind.RelativeOrAbsolute));

    /// <summary>A body that does not announce its size, like a chunked response.</summary>
    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly long _length;

        public UnknownLengthContent(long length, string mediaType)
        {
            _length = length;
            Headers.ContentType = new(mediaType);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] chunk = new byte[64 * 1024];
            for (long written = 0; written < _length; written += chunk.Length)
            {
                await stream.WriteAsync(chunk);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
