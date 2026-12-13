using System.Text;
using Presence.Configuration;
using Presence.Security;
using Presence.Steam;
using Presence.Users;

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

            Artwork artwork = ParseArtwork(variant);

            Directory.CreateDirectory(options.ImagesDirectory);
            string path = Path.Combine(options.ImagesDirectory, CacheFileName(appId, artwork));

            if (!File.Exists(path))
            {
                await DownloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!File.Exists(path))
                    {
                        byte[]? image = await DownloadAsync(
                            httpClientFactory.CreateClient(), appId, artwork, cancellationToken).ConfigureAwait(false);

                        if (image is null)
                        {
                            // Let browsers remember the miss for a day instead of
                            // re-asking on every render.
                            context.Response.Headers.CacheControl = "public, max-age=86400";
                            return Results.NotFound();
                        }

                        await AtomicFile.WriteAsync(path, new MemoryStream(image)).ConfigureAwait(false);
                    }
                }
                finally
                {
                    DownloadLock.Release();
                }
            }

            context.Response.Headers.CacheControl = "public, max-age=604800, immutable";
            return Results.File(path, "image/jpeg");
        }).RequireRole(Role.Visitor);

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
                    await AtomicFile.WriteAsync(path, new MemoryStream(bytes)).ConfigureAwait(false);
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
        }).RequireRole(Role.Visitor);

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
                        await AtomicFile.WriteAsync(avatarPath, new MemoryStream(bytes)).ConfigureAwait(false);
                        await AtomicFile.WriteAsync(markerPath, new MemoryStream(Encoding.UTF8.GetBytes(hash)))
                            .ConfigureAwait(false);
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
        }).RequireRole(Role.Visitor);
    }

    /// <summary>Hash-like file name only — no path separators, no traversal.</summary>
    private static bool IsSafeIconName(string icon) =>
        icon.Length is > 4 and <= 128
        && icon.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        && icon.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')
        && !icon.Contains("..", StringComparison.Ordinal);

    /// <summary>
    /// "portrait" = the 600x900 library cover (library grid look); "hero" = the
    /// wide library banner behind the dashboard's top game; anything else = the
    /// small landscape capsule.
    /// </summary>
    private static Artwork ParseArtwork(string? variant) =>
        variant?.ToUpperInvariant() switch
        {
            "PORTRAIT" => Artwork.Portrait,
            "HERO" => Artwork.Hero,
            _ => Artwork.Landscape,
        };

    private static string CacheFileName(long appId, Artwork artwork) =>
        artwork switch
        {
            Artwork.Portrait => $"{appId}_portrait.jpg",
            Artwork.Hero => $"{appId}_hero.jpg",
            _ => $"{appId}.jpg",
        };

    private static async Task<byte[]?> DownloadAsync(
        HttpClient client,
        long appId,
        Artwork artwork,
        CancellationToken cancellationToken)
    {
        string apps = $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}";

        // Try several artwork sizes: some newer/unreleased apps miss
        // capsule_231x87 or header.jpg but still ship the larger capsules.
        string[] urls = artwork switch
        {
            Artwork.Portrait => [$"{apps}/library_600x900.jpg", $"{apps}/library_600x900_2x.jpg"],
            Artwork.Hero => [$"{apps}/library_hero.jpg", $"{apps}/header.jpg"],
            _ =>
            [
                $"{apps}/capsule_231x87.jpg",
                $"{apps}/header.jpg",
                $"{apps}/capsule_616x353.jpg",
                $"{apps}/library_600x900.jpg",
            ],
        };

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

    private enum Artwork
    {
        Landscape,
        Portrait,
        Hero,
    }
}
