using Presence.FreeGames;

namespace Presence.Api;

/// <summary>Running and upcoming giveaways on other launchers (alerts only).</summary>
internal static class OtherStoresFreeGamesEndpoints
{
    public static void MapOtherStoresFreeGamesEndpoints(this WebApplication app)
    {
        app.MapGet("/api/free-games/other", (OtherStoresFreeGamesWatcher watcher) =>
            TypedResults.Ok(watcher.Current));

        // Giveaway artwork, served from this origin. The browser names a giveaway
        // by its key; the image URL itself only ever comes from the parsed feed.
        app.MapGet("/api/free-games/other/image", async (
            string? key,
            HttpContext context,
            OtherStoresFreeGamesWatcher watcher,
            GiveawayImageCache images,
            CancellationToken cancellationToken) =>
        {
            StoreGiveaway? giveaway = watcher.Current.FirstOrDefault(candidate => candidate.Key == key);
            if (giveaway is null)
            {
                return Results.NotFound();
            }

            CachedImage? image = await images.GetAsync(giveaway, cancellationToken).ConfigureAwait(false);
            if (image is null)
            {
                context.Response.Headers.CacheControl = "public, max-age=86400";
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=604800, immutable";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(image.Path, image.ContentType);
        });
    }
}
