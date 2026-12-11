using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Presence.FreeGames;

/// <summary>An image file in the cache and the content type to serve it with.</summary>
internal sealed record CachedImage(string Path, string ContentType);

/// <summary>
/// Downloads the artwork of another store's giveaway once and keeps it in the
/// data volume, so the browser only ever loads it from this origin.
///
/// The image URL comes from the parsed store feed, never from the browser, and
/// is fetched only from <see cref="AllowedHost"/> over HTTPS, without following
/// redirects, as a bounded JPEG, PNG or WebP body.
/// </summary>
internal sealed class GiveawayImageCache(IHttpClientFactory httpClientFactory, string directory) : IDisposable
{
    /// <summary>Named client registered with redirects off and <see cref="Timeout"/>.</summary>
    public const string HttpClientName = "giveaway-images";

    /// <summary>Epic's wide offer thumbnails weigh a few hundred KB.</summary>
    public const long MaxImageBytes = 2 * 1024 * 1024;

    /// <summary>The only host the Epic feed serves its artwork from.</summary>
    public const string AllowedHost = "cdn1.epicgames.com";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Accepted content types and the file extension each is cached under.</summary>
    private static readonly FrozenDictionary<string, string> ExtensionByContentType =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["image/jpeg"] = ".jpg",
            ["image/png"] = ".png",
            ["image/webp"] = ".webp",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _downloadLock = new(1, 1);

    /// <summary>The giveaway's cached image, downloaded first if needed; null when there is none to serve.</summary>
    public async Task<CachedImage?> GetAsync(StoreGiveaway giveaway, CancellationToken cancellationToken)
    {
        string basePath = Path.Combine(directory, HashedName(giveaway.Key));

        CachedImage? cached = FindCached(basePath);
        if (cached is not null || !TryGetSource(giveaway.ImageUrl, out Uri? source))
        {
            return cached;
        }

        await _downloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return FindCached(basePath) ?? await DownloadAsync(source, basePath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _downloadLock.Release();
        }
    }

    /// <summary>True for an HTTPS URL on <see cref="AllowedHost"/>, default port, no user info.</summary>
    public static bool TryGetSource(string? imageUrl, [NotNullWhen(true)] out Uri? source)
    {
        source = Uri.TryCreate(imageUrl, UriKind.Absolute, out Uri? uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && uri.UserInfo.Length == 0
            && string.Equals(uri.Host, AllowedHost, StringComparison.OrdinalIgnoreCase)
                ? uri
                : null;
        return source is not null;
    }

    public void Dispose() => _downloadLock.Dispose();

    /// <summary>The key is feed data: only its hash ever reaches the file system.</summary>
    private static string HashedName(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static CachedImage? FindCached(string basePath) =>
        ExtensionByContentType
            .Select(pair => new CachedImage(basePath + pair.Value, pair.Key))
            .FirstOrDefault(image => File.Exists(image.Path));

    private async Task<CachedImage?> DownloadAsync(Uri source, string basePath, CancellationToken cancellationToken)
    {
        using HttpClient client = httpClientFactory.CreateClient(HttpClientName);
        // Buffering the body enforces the cap even when Content-Length is missing or wrong.
        client.MaxResponseContentBufferSize = MaxImageBytes;

        try
        {
            using HttpResponseMessage response = await client.GetAsync(source, cancellationToken).ConfigureAwait(false);

            // A redirect is not followed (see HttpClientName) and lands here as a miss.
            string? contentType = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode
                || contentType is null
                || !ExtensionByContentType.TryGetValue(contentType, out string? extension))
            {
                return null;
            }

            Directory.CreateDirectory(directory);
            CachedImage image = new(basePath + extension, contentType.ToLowerInvariant());
            Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                await AtomicFile.WriteAsync(image.Path, body).ConfigureAwait(false);
            }

            return image;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }
}
