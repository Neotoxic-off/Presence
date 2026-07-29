using Presence.Steam;

namespace Presence.Api;

public sealed record FreeGamesResponse(
    IReadOnlyList<FreeGame> Games,
    string? LastRefresh);

/// <summary>Account that should claim the listed games.</summary>
public sealed record ClaimFreeGamesRequest(string? Username);

/// <summary>
/// Games that cost nothing right now, and a one-click claim on one account.
/// </summary>
public static class FreeGamesEndpoints
{
    public static void MapFreeGamesEndpoints(this WebApplication app)
    {
        app.MapGet("/api/free-games", (FreeGamesWatcher watcher) =>
            Results.Ok(new FreeGamesResponse(
                watcher.Current,
                watcher.LastRefresh?.ToString("O"))));

        // Manual sweep, for when you don't want to wait for the next cycle.
        app.MapPost("/api/free-games/refresh", async (
            FreeGamesWatcher watcher,
            CancellationToken cancellationToken) =>
            Results.Ok(new FreeGamesResponse(
                await watcher.RefreshAsync(cancellationToken),
                watcher.LastRefresh?.ToString("O"))));

        app.MapPost("/api/free-games/claim", async (
            ClaimFreeGamesRequest request,
            FreeGamesWatcher watcher,
            PresenceManager manager) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username))
            {
                return Results.BadRequest(new { error = "username is required" });
            }

            uint[] appIds = watcher.Current.Select(game => game.AppId).ToArray();

            if (appIds.Length == 0)
            {
                return Results.BadRequest(new { error = "nothing free to claim right now" });
            }

            FreeLicenseResult result =
                await manager.RequestFreeLicensesAsync(request.Username, appIds);

            return result.Ok
                ? Results.Ok(result)
                : Results.BadRequest(new { error = result.Message });
        });
    }
}
