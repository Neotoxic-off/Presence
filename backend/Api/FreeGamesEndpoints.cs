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
    /// account. Every game is offered, including limited "free to keep"
    /// promotions: plenty of them are grantable over the client session, and
    /// pre-filtering them on the <c>is_free</c> flag reported claimable games as
    /// store-only. A promotion Steam did refuse comes back as <c>StoreOnly</c>,
    /// so the count never implies a giveaway landed on the account.
    /// </summary>
    public static async Task<FreeLicenseResult> ClaimAsync(
        PresenceManager manager,
        string username,
        IReadOnlyList<FreeGame> games)
    {
        uint[] requested = games
            .Select(game => game.AppId)
            .Where(appId => appId > 0)
            .Distinct()
            .ToArray();

        if (requested.Length == 0)
        {
            return new FreeLicenseResult(false, [], "Nothing to claim", []);
        }

        FreeLicenseResult result = await manager.RequestFreeLicensesAsync(username, requested);

        HashSet<uint> ungranted = [.. result.Ungranted ?? requested.Except(result.Granted).ToArray()];

        FreeGame[] storeOnly = games
            .Where(game => ungranted.Contains(game.AppId) && !game.PermanentlyFree)
            .DistinctBy(game => game.AppId)
            .ToArray();

        FreeGame[] owned = games
            .Where(game => ungranted.Contains(game.AppId) && game.PermanentlyFree)
            .DistinctBy(game => game.AppId)
            .ToArray();

        // Steam's "OK, nothing granted" is the same answer for both cases, so the
        // reason is spelled out here where the free/promo distinction is known.
        List<string> parts = [];

        if (result.Granted.Count > 0)
        {
            parts.Add($"added {result.Granted.Count} game(s) to {username}");
        }

        if (storeOnly.Length > 0)
        {
            parts.Add(
                $"{Names(storeOnly)} — free-to-keep promotion, Steam only hands those out "
                + "from the store page, take them from the Steam client");
        }

        if (owned.Length > 0)
        {
            parts.Add($"{Names(owned)} — already on {username}");
        }

        string message = parts.Count == 0
            ? result.Message
            : (result.Granted.Count > 0 ? string.Empty : "Nothing added — ")
                + string.Join("; ", parts);

        return result with
        {
            Message = message,
            StoreOnly = storeOnly.Select(game => game.AppId).ToArray(),
        };
    }

    private static string Names(IReadOnlyList<FreeGame> games) =>
        string.Join(", ", games.Take(5).Select(game => game.Name))
        + (games.Count > 5 ? $" (+{games.Count - 5})" : string.Empty);
}
