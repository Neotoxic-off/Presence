using Presence.Configuration;
using Presence.Steam;

namespace Presence.Api;

/// <summary>
/// Serves game artwork from the data volume, downloading it from the Steam CDN
/// once on first request so browsers never hit the CDN directly.
/// </summary>
internal static class AppImageEndpoints
{
    private static readonly SemaphoreSlim DownloadLock = new(1, 1);

    public static void MapAppImageEndpoints(this WebApplication app)
    {
        app.MapGet("/api/apps/{appId:long}/image", async (
            long appId,
            string? variant,
            HttpContext context,
            PresenceOptions options,
            IHttpClientFactory httpClientFactory,
            CancellationToken cancellationToken) =>
        {
            if (appId <= 0)
            {
                return Results.NotFound();
            }

            // "portrait" = the 600x900 library cover (Steam library grid look);
            // default = the small landscape capsule.
            bool portrait = string.Equals(variant, "portrait", StringComparison.OrdinalIgnoreCase);

            Directory.CreateDirectory(options.ImagesDirectory);
            string path = Path.Combine(
                options.ImagesDirectory, portrait ? $"{appId}_portrait.jpg" : $"{appId}.jpg");

            if (!File.Exists(path))
            {
                await DownloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!File.Exists(path))
                    {
                        byte[]? image = await DownloadAsync(
                            httpClientFactory.CreateClient(), appId, portrait, cancellationToken).ConfigureAwait(false);

                        if (image is null)
                        {
                            // Let browsers remember the miss for a day instead of
                            // re-asking on every render.
                            context.Response.Headers.CacheControl = "public, max-age=86400";
                            return Results.NotFound();
                        }

                        await File.WriteAllBytesAsync(path, image, cancellationToken).ConfigureAwait(false);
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

        // Achievement artwork. The icon name comes straight from the game's
        // stats schema, so it is checked against the expected hash-like shape
        // before it ever reaches the filesystem or the CDN.
        app.MapGet("/api/apps/{appId:long}/achievement/{icon}", async (
            long appId,
            string icon,
            HttpContext context,
            PresenceOptions options,
            IHttpClientFactory httpClientFactory,
            CancellationToken cancellationToken) =>
        {
            if (appId <= 0 || !IsSafeIconName(icon))
            {
                return Results.NotFound();
            }

            string directory = Path.Combine(options.ImagesDirectory, "achievements");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"{appId}_{icon}");

            if (!File.Exists(path))
            {
                try
                {
                    byte[] bytes = await httpClientFactory.CreateClient().GetByteArrayAsync(
                        new Uri($"https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/{appId}/{icon}"),
                        cancellationToken).ConfigureAwait(false);
                    await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                    when (exception is HttpRequestException or TaskCanceledException)
                {
                    context.Response.Headers.CacheControl = "public, max-age=86400";
                    return Results.NotFound();
                }
            }

            context.Response.Headers.CacheControl = "public, max-age=604800, immutable";
            return Results.File(path, "image/jpeg");
        });

        // Player avatar, cached in the volume and refreshed when the hash
        // changes (the worker re-checks the profile once a day).
        app.MapGet("/api/players/{username}/avatar", async (
            string username,
            HttpContext context,
            PresenceOptions options,
            IAvatarHashSource manager,
            IHttpClientFactory httpClientFactory,
            CancellationToken cancellationToken) =>
        {
            Directory.CreateDirectory(options.ImagesDirectory);

            string safeName = string.Concat(
                username.Select(character =>
                    Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
            string avatarPath = Path.Combine(options.ImagesDirectory, $"avatar_{safeName}.jpg");
            string markerPath = avatarPath + ".hash";

            string? hash = manager.GetAvatarHash(username);

            if (hash is not null)
            {
                string? cachedHash = File.Exists(markerPath)
                    ? await File.ReadAllTextAsync(markerPath, cancellationToken).ConfigureAwait(false)
                    : null;

                if (cachedHash != hash || !File.Exists(avatarPath))
                {
                    try
                    {
                        byte[] bytes = await httpClientFactory.CreateClient().GetByteArrayAsync(
                            new Uri($"https://avatars.akamai.steamstatic.com/{hash}_full.jpg"),
                            cancellationToken).ConfigureAwait(false);
                        await File.WriteAllBytesAsync(avatarPath, bytes, cancellationToken).ConfigureAwait(false);
                        await File.WriteAllTextAsync(markerPath, hash, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                        when (exception is HttpRequestException or TaskCanceledException)
                    {
                        // keep whatever is cached
                    }
                }
            }

            if (!File.Exists(avatarPath))
            {
                context.Response.Headers.CacheControl = "public, max-age=3600";
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=3600";
            return Results.File(avatarPath, "image/jpeg");
        });
    }

    /// <summary>Hash-like file name only — no path separators, no traversal.</summary>
    private static bool IsSafeIconName(string icon) =>
        icon.Length is > 4 and <= 128
        && icon.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        && icon.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')
        && !icon.Contains("..", StringComparison.Ordinal);

    private static async Task<byte[]?> DownloadAsync(
        HttpClient client,
        long appId,
        bool portrait,
        CancellationToken cancellationToken)
    {
        // Try several artwork sizes: some newer/unreleased apps miss
        // capsule_231x87 or header.jpg but still ship the larger capsules.
        string[] urls = portrait
            ?
            [
                $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/library_600x900.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/library_600x900_2x.jpg",
            ]
            :
            [
                $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/capsule_231x87.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/header.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/capsule_616x353.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/library_600x900.jpg",
            ];

        foreach (string url in urls)
        {
            try
            {
                using HttpResponseMessage response = await client.GetAsync(new Uri(url), cancellationToken).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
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
