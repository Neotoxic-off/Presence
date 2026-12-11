using Presence.FreeGames;

namespace Presence.Api;

/// <summary>Running and upcoming giveaways on other launchers (alerts only).</summary>
internal static class OtherStoresFreeGamesEndpoints
{
    public static void MapOtherStoresFreeGamesEndpoints(this WebApplication app) =>
        app.MapGet("/api/free-games/other", (OtherStoresFreeGamesWatcher watcher) =>
            TypedResults.Ok(watcher.Current));
}
