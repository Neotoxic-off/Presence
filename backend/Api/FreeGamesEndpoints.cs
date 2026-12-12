using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

/// <param name="Owned">Running account → the listed games already in its library.</param>
internal sealed record FreeGamesResponse(
    IReadOnlyList<FreeGame> Games,
    string? LastRefresh,
    bool AutoClaim,
    IReadOnlyDictionary<string, IReadOnlyList<uint>> Owned);

/// <summary>Account that should claim the listed games; none means every running account.</summary>
internal sealed record ClaimFreeGamesRequest(string? Username);

/// <summary>Turns the claim-on-sight behaviour on or off.</summary>
internal sealed record AutoClaimRequest(bool Enabled);

/// <summary>What one account's claim came to.</summary>
internal sealed record AccountClaimResult(string Username, FreeLicenseResult Result);

/// <param name="Accounts">One result per running account, in the order they were claimed.</param>
/// <param name="NotRunning">Accounts skipped: no live session to claim on.</param>
internal sealed record ClaimAllResult(IReadOnlyList<AccountClaimResult> Accounts, IReadOnlyList<string> NotRunning);

/// <summary>
/// Games that cost nothing right now, and a one-click claim on every running
/// account (or on one).
/// </summary>
internal static class FreeGamesEndpoints
{
    public static void MapFreeGamesEndpoints(this WebApplication app)
    {
        app.MapGet("/api/free-games", async (FreeGamesWatcher watcher, IFreeLicenseClaimer manager) =>
            Results.Ok(await ResponseAsync(watcher, manager, watcher.Current).ConfigureAwait(false)));

        // Manual sweep, for when you don't want to wait for the next cycle.
        app.MapPost("/api/free-games/refresh", async (
            FreeGamesWatcher watcher,
            IFreeLicenseClaimer manager,
            CancellationToken cancellationToken) =>
            Results.Ok(await ResponseAsync(
                watcher,
                manager,
                await watcher.RefreshAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false)));

        app.MapPost("/api/free-games/auto-claim", async (
            AutoClaimRequest request,
            FreeGamesWatcher watcher,
            IFreeLicenseClaimer manager) =>
        {
            watcher.SetAutoClaim(request.Enabled);
            return Results.Ok(await ResponseAsync(watcher, manager, watcher.Current).ConfigureAwait(false));
        });

        app.MapPost("/api/free-games/claim", async (
            ClaimFreeGamesRequest request,
            FreeGamesWatcher watcher,
            IFreeLicenseClaimer manager,
            IAccountRepository accounts) =>
        {
            IReadOnlyList<FreeGame> games = watcher.Current;

            if (games.Count == 0)
            {
                return Results.BadRequest(new { error = "nothing free to claim right now" });
            }

            if (string.IsNullOrWhiteSpace(request.Username))
            {
                return await ClaimEveryAccountAsync(manager, accounts, games).ConfigureAwait(false);
            }

            FreeLicenseResult result = await ClaimAsync(manager, request.Username, games).ConfigureAwait(false);

            return result.Ok
                ? Results.Ok(result)
                : Results.BadRequest(new { error = result.Message });
        });
    }

    /// <summary>
    /// The listed games on every running account; a 400 when none runs. Each
    /// account's own outcome, failures included, is in its entry.
    /// </summary>
    private static async Task<IResult> ClaimEveryAccountAsync(
        IFreeLicenseClaimer manager,
        IAccountRepository accounts,
        IReadOnlyList<FreeGame> games)
    {
        // Not the request's token: a page closed half-way must not leave the last accounts unclaimed.
        IReadOnlyList<AccountClaimResult> claims =
            await ClaimOnRunningAccountsAsync(manager, games, CancellationToken.None).ConfigureAwait(false);

        if (claims.Count == 0)
        {
            return Results.BadRequest(new { error = "No account is running — start one first" });
        }

        HashSet<string> claimed = new(claims.Select(claim => claim.Username), StringComparer.OrdinalIgnoreCase);
        string[] notRunning = [.. accounts.GetAll().Select(account => account.Username).Where(username => !claimed.Contains(username))];

        return Results.Ok(new ClaimAllResult(claims, notRunning));
    }

    /// <summary>
    /// <see cref="ClaimAsync"/> on each running account, one after another:
    /// Steam rate-limits license requests.
    /// </summary>
    public static async Task<IReadOnlyList<AccountClaimResult>> ClaimOnRunningAccountsAsync(
        IFreeLicenseClaimer manager,
        IReadOnlyList<FreeGame> games,
        CancellationToken cancellationToken)
    {
        List<AccountClaimResult> claims = [];

        foreach (string username in manager.RunningUsernames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            claims.Add(new AccountClaimResult(username, await ClaimAsync(manager, username, games).ConfigureAwait(false)));
        }

        return claims;
    }

    /// <summary>The listed games, plus which of them each running account already owns.</summary>
    private static async Task<FreeGamesResponse> ResponseAsync(
        FreeGamesWatcher watcher,
        IFreeLicenseClaimer manager,
        IReadOnlyList<FreeGame> games)
    {
        // Base games ride along so the page can tell a DLC the account cannot take yet.
        uint[] appIds = [.. games.Select(game => game.AppId).Concat(BaseAppIds(games)).Distinct()];
        IReadOnlyDictionary<string, IReadOnlyList<uint>> owned = games.Count == 0
            ? new Dictionary<string, IReadOnlyList<uint>>()
            : await manager.OwnedAppsAsync(appIds, FreePackages(games)).ConfigureAwait(false);

        return new FreeGamesResponse(games, watcher.LastRefresh?.ToString("O"), watcher.AutoClaim, owned);
    }

    /// <summary>
    /// Asks Steam for the free licenses of <paramref name="games"/> on one
    /// account: the client session grants free-to-play titles, and a
    /// free-to-keep promotion it refuses is claimed through the store with its
    /// free package. Only what the library shows counts as added, games already
    /// owned are skipped. A promotion with no free package is never requested,
    /// Steam always refuses it: it comes back as <c>StoreOnly</c>. A DLC whose
    /// base game the account does not own is never requested either, Steam
    /// refuses it too: it comes back as <c>NeedsBaseGame</c>, not as a failure.
    /// </summary>
    public static async Task<FreeLicenseResult> ClaimAsync(
        IFreeLicenseClaimer manager,
        string username,
        IReadOnlyList<FreeGame> games)
    {
        IReadOnlyList<uint> needsBaseGame = await NeedsBaseGameAsync(manager, username, games).ConfigureAwait(false);
        uint[] requested = games
            .Where(game => !IsStoreOnly(game))
            .Select(game => game.AppId)
            .Where(appId => appId > 0)
            .Except(needsBaseGame)
            .ToArray();

        if (requested.Length == 0)
        {
            bool anyStoreOnly = games.Any(game => game.AppId > 0 && IsStoreOnly(game));
            FreeLicenseResult nothing = new(false, [], "Nothing to claim", []);

            // Skipping a DLC that needs its base game is no failure; a store-only promotion still is.
            return anyStoreOnly || needsBaseGame.Count > 0
                ? Summarize(
                    username,
                    games,
                    requested,
                    nothing with { Ok = !anyStoreOnly, Ungranted = [], NeedsBaseGame = needsBaseGame })
                : nothing;
        }

        FreeLicenseResult result =
            await manager.RequestFreeLicensesAsync(username, requested, FreePackages(games)).ConfigureAwait(false);

        // A request Steam never saw (account stopped, not logged on) carries no
        // per-game outcome, only its own reason: explaining each game would hide it.
        return result.Ok || result.Ungranted is not null
            ? Summarize(username, games, requested, result with { NeedsBaseGame = needsBaseGame })
            : result;
    }

    /// <summary>
    /// The listed DLC whose base game <paramref name="username"/> does not own.
    /// Empty when the account is not running or its library could not be read:
    /// ownership is unknown then, so every DLC is tried as before.
    /// </summary>
    private static async Task<IReadOnlyList<uint>> NeedsBaseGameAsync(
        IFreeLicenseClaimer manager,
        string username,
        IReadOnlyList<FreeGame> games)
    {
        FreeGame[] dlc = [.. games.Where(game => game.AppId > 0 && game.BaseAppId is > 0 && !IsStoreOnly(game))];

        if (dlc.Length == 0)
        {
            return [];
        }

        IReadOnlyDictionary<string, IReadOnlyList<uint>> owned =
            await manager.OwnedAppsAsync([.. BaseAppIds(dlc).Distinct()], null).ConfigureAwait(false);

        return owned.TryGetValue(username, out IReadOnlyList<uint>? ownedBases)
            ? [.. dlc.Where(game => !ownedBases.Contains(game.BaseAppId ?? 0)).Select(game => game.AppId).Distinct()]
            : [];
    }

    private static IEnumerable<uint> BaseAppIds(IEnumerable<FreeGame> games) =>
        games.Where(game => game.BaseAppId is > 0).Select(game => game.BaseAppId ?? 0);

    /// <summary>
    /// Auto-claim on an account whose session just came up: every listed game,
    /// when auto-claim is on. Null when it is off or nothing is free.
    /// </summary>
    public static async Task<FreeLicenseResult?> AutoClaimOnLogonAsync(
        FreeGamesWatcher watcher,
        IFreeLicenseClaimer manager,
        string username)
    {
        IReadOnlyList<FreeGame> games = watcher.Current;

        return watcher.AutoClaim && games.Count > 0
            ? await ClaimAsync(manager, username, games).ConfigureAwait(false)
            : null;
    }

    /// <summary>App id → free package id of the games that have one.</summary>
    public static Dictionary<uint, uint> FreePackages(IEnumerable<FreeGame> games) =>
        games
            .Where(game => game.PackageId is > 0)
            .DistinctBy(game => game.AppId)
            .ToDictionary(game => game.AppId, game => game.PackageId ?? 0);

    /// <summary>
    /// Names what landed, what was already owned and why the rest did not. A
    /// promotion with no free package is named apart: it can only be taken
    /// from the store page.
    /// </summary>
    public static FreeLicenseResult Summarize(
        string username,
        IReadOnlyList<FreeGame> games,
        IReadOnlyList<uint> requested,
        FreeLicenseResult result)
    {
        HashSet<uint> alreadyOwned = [.. result.AlreadyOwned ?? []];
        HashSet<uint> ungranted = [.. result.Ungranted ?? requested.Except(result.Granted).Except(alreadyOwned).ToArray()];
        FreeGame[] listed = games.Where(game => game.AppId > 0).DistinctBy(game => game.AppId).ToArray();
        FreeGame[] missed = listed.Where(game => ungranted.Contains(game.AppId)).ToArray();

        // Never requested, so named from the listing; one Steam counted as owned is not store-only.
        FreeGame[] storeOnly = listed
            .Where(game => IsStoreOnly(game) && !alreadyOwned.Contains(game.AppId) && !result.Granted.Contains(game.AppId))
            .ToArray();
        FreeGame[] refused = missed.Except(storeOnly).ToArray();
        FreeGame[] owned = listed.Where(game => alreadyOwned.Contains(game.AppId)).ToArray();
        HashSet<uint> needsBaseGame = [.. result.NeedsBaseGame ?? []];

        List<string> parts = [];

        if (result.Granted.Count > 0)
        {
            parts.Add($"added {result.Granted.Count} game(s) to {username}");
        }

        if (storeOnly.Length > 0)
        {
            parts.Add(
                $"{Names(storeOnly)} — free-to-keep promotion with no free package listed, "
                + "take it from the store page");
        }

        parts.AddRange(refused.Select(game =>
            $"{game.Name} — {result.Reasons?.GetValueOrDefault(game.AppId) ?? "Steam did not grant it"}"));

        parts.AddRange(listed
            .Where(game => needsBaseGame.Contains(game.AppId))
            .Select(game => $"{game.Name} — needs the base game {game.BaseName ?? $"app {game.BaseAppId}"}"));

        if (owned.Length > 0)
        {
            parts.Add($"{Names(owned)} — already in {username}'s library");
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

    /// <summary>A free-to-keep promotion with no free package: only the store page can claim it.</summary>
    private static bool IsStoreOnly(FreeGame game) => !game.PermanentlyFree && game.PackageId is null;

    private static string Names(FreeGame[] games) =>
        string.Join(", ", games.Take(5).Select(game => game.Name))
        + (games.Length > 5 ? $" (+{games.Length - 5})" : string.Empty);
}
