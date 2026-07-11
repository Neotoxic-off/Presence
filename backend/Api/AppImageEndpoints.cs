using Presence.Configuration;

namespace Presence.Api;

/// <summary>
/// Serves game artwork from the data volume, downloading it from the Steam CDN
/// once on first request so browsers never hit the CDN directly.
/// </summary>
public static class AppImageEndpoints
{
    private static readonly SemaphoreSlim DownloadLock = new(1, 1);

    public static void MapAppImageEndpoints(this WebApplication app)
    {
        app.MapGet("/api/apps/{appId:long}/image", async (
            long appId,
            HttpContext context,
            PresenceOptions options,
            IHttpClientFactory httpClientFactory,
            CancellationToken cancellationToken) =>
        {
            if (appId <= 0)
            {
                return Results.NotFound();
            }

            Directory.CreateDirectory(options.ImagesDirectory);
            string path = Path.Combine(options.ImagesDirectory, $"{appId}.jpg");

            if (!File.Exists(path))
            {
                await DownloadLock.WaitAsync(cancellationToken);
                try
                {
                    if (!File.Exists(path))
                    {
                        byte[]? image = await DownloadAsync(
                            httpClientFactory.CreateClient(), appId, cancellationToken);

                        if (image is null)
                        {
                            // Let browsers remember the miss for a day instead of
                            // re-asking on every render.
                            context.Response.Headers.CacheControl = "public, max-age=86400";
                            return Results.NotFound();
                        }

                        await File.WriteAllBytesAsync(path, image, cancellationToken);
                    }
                }
                finally
                {
                    DownloadLock.Release();
                }
            }

            context.Response.Headers.CacheControl = "public, max-age=604800, immutable";
            return Results.File(path, "image/jpeg");
        });
    }

    private static async Task<byte[]?> DownloadAsync(
        HttpClient client,
        long appId,
        CancellationToken cancellationToken)
    {
        // header.jpg first: wide format suited to the row banners, and it
        // exists for nearly every app; capsule as fallback.
        string[] urls =
        [
            $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/header.jpg",
            $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/capsule_231x87.jpg",
        ];

        foreach (string url in urls)
        {
            try
            {
                using HttpResponseMessage response = await client.GetAsync(url, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadAsByteArrayAsync(cancellationToken);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // try the next source
            }
        }

        return null;
    }
}
