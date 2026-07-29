using Presence.Steam;

namespace Presence.Api;

public sealed record FreeGamesResponse(
    IReadOnlyList<FreeGame> Games,
    string? LastRefresh,
    bool AutoClaim);

/// <summary>Account that should claim the listed games.</summary>
public sealed record ClaimFreeGamesRequest(string? Username);

/// <summary>Turns the claim-on-sight behaviour on or off.</summary>
public sealed record AutoClaimRequest(bool Enabled);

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
                watcher.LastRefresh?.ToString("O"),
                watcher.AutoClaim)));

        // Manual sweep, for when you don't want to wait for the next cycle.
        app.MapPost("/api/free-games/refresh", async (
            FreeGamesWatcher watcher,
            CancellationToken cancellationToken) =>
            Results.Ok(new FreeGamesResponse(
                await watcher.RefreshAsync(cancellationToken),
                watcher.LastRefresh?.ToString("O"),
                watcher.AutoClaim)));

        app.MapPost("/api/free-games/auto-claim", (
            AutoClaimRequest request,
            FreeGamesWatcher watcher) =>
        {
            watcher.SetAutoClaim(request.Enabled);
            return Results.Ok(new FreeGamesResponse(
                watcher.Current,
                watcher.LastRefresh?.ToString("O"),
                watcher.AutoClaim));
        });

        app.MapPost("/api/free-games/claim", async (
            ClaimFreeGamesRequest request,
            FreeGamesWatcher watcher,
            PresenceManager manager) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username))
            {
                return Results.BadRequest(new { error = "username is required" });
            }

            IReadOnlyList<FreeGame> games = watcher.Current;

            if (games.Count == 0)
            {
                return Results.BadRequest(new { error = "nothing free to claim right now" });
            }

            FreeLicenseResult result = await ClaimAsync(manager, request.Username, games);

            return result.Ok
                ? Results.Ok(result)
                : Results.BadRequest(new { error = result.Message });
        });
    }

    /// <summary>
    /// Asks Steam for the free licenses of <paramref name="games"/> on one
    /// account. Only permanently-free titles are sent: a limited "free to keep"
    /// promotion is a store-side purchase, and <c>RequestFreeLicense</c> drops
    /// it without a word — so those ids come back as <c>StoreOnly</c> instead of
    /// being reported as added.
    /// </summary>
    public static async Task<FreeLicenseResult> ClaimAsync(
        PresenceManager manager,
        string username,
        IReadOnlyList<FreeGame> games)
    {
        uint[] claimable = games
            .Where(game => game.PermanentlyFree)
            .Select(game => game.AppId)
            .ToArray();

        uint[] storeOnly = games
            .Where(game => !game.PermanentlyFree)
            .Select(game => game.AppId)
            .ToArray();

        if (claimable.Length == 0)
        {
            return new FreeLicenseResult(
                false,
                [],
                "Nothing here can be claimed over the client session — these giveaways "
                + "only exist as a store button, take them from the Steam client",
                storeOnly);
        }

        FreeLicenseResult result = await manager.RequestFreeLicensesAsync(username, claimable);

        return result with { StoreOnly = storeOnly };
    }
}
