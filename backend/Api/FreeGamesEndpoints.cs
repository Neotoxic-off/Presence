using System.Security.Claims;
using Presence.Accounts;
using Presence.Security;
using Presence.Steam;
using Presence.Users;

namespace Presence.Api;

/// <param name="Owned">Account with a live session → the listed games already in its library; a stopped account is absent (unknown).</param>
internal sealed record FreeGamesResponse(
    IReadOnlyList<FreeGame> Games,
    string? LastRefresh,
    bool AutoClaim,
    IReadOnlyDictionary<string, IReadOnlyList<uint>> Owned);

/// <summary>Account that should claim the listed games; none means every account.</summary>
internal sealed record ClaimFreeGamesRequest(string? Username);

/// <summary>Turns the claim-on-sight behaviour on or off.</summary>
internal sealed record AutoClaimRequest(bool Enabled);

/// <summary>What one account's claim came to, or why it could not claim.</summary>
internal sealed record AccountClaimResult(string Username, FreeLicenseResult Result);

/// <param name="Accounts">One result per account, running or stopped, in the order they were claimed.</param>
internal sealed record ClaimAllResult(IReadOnlyList<AccountClaimResult> Accounts);

/// <summary>
/// Games that cost nothing right now, and a one-click claim on every account
/// (or on one); a stopped account claims in a short claim-only session.
/// </summary>
internal static class FreeGamesEndpoints
{
    public static void MapFreeGamesEndpoints(this WebApplication app)
    {
        app.MapGet("/api/free-games", async (FreeGamesWatcher watcher, IFreeLicenseClaimer manager, ClaimsPrincipal user) =>
        {
            FreeGamesResponse response = await ResponseAsync(watcher, manager, watcher.Current).ConfigureAwait(false);
            var scope = AccountScope.Of(user);

            return Results.Ok(response with
            {
                Owned = response.Owned
                    .Where(pair => scope.Includes(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value),
            });
        }).RequireRole(Role.Visitor);

        // Manual sweep, for when you don't want to wait for the next cycle.
        app.MapPost("/api/free-games/refresh", async (
            FreeGamesWatcher watcher,
            IFreeLicenseClaimer manager,
            CancellationToken cancellationToken) =>
            Results.Ok(await ResponseAsync(
                watcher,
                manager,
                await watcher.RefreshAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false)))
            .RequireRole(Role.Operator);

        app.MapPost("/api/free-games/auto-claim", async (
            AutoClaimRequest request,
            FreeGamesWatcher watcher,
            IFreeLicenseClaimer manager) =>
        {
            watcher.SetAutoClaim(request.Enabled);
            return Results.Ok(await ResponseAsync(watcher, manager, watcher.Current).ConfigureAwait(false));
        }).RequireRole(Role.Operator);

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

            FreeLicenseResult result = await ClaimOnAccountAsync(manager, request.Username, games, CancellationToken.None)
                .ConfigureAwait(false);

            return result.Ok
                ? Results.Ok(result)
                : Results.BadRequest(new { error = result.Message });
        }).RequireRole(Role.Operator);
    }

    /// <summary>
    /// The listed games on every account, running or stopped; a 400 when there
    /// is none. Each account's own outcome, failures included, is in its entry.
    /// </summary>
    private static async Task<IResult> ClaimEveryAccountAsync(
        IFreeLicenseClaimer manager,
        IAccountRepository accounts,
        IReadOnlyList<FreeGame> games)
    {
        string[] usernames = [.. accounts.GetAll().Select(account => account.Username)];

        if (usernames.Length == 0)
        {
            return Results.BadRequest(new { error = "No account in Presence — add one first" });
        }

        // Not the request's token: a page closed half-way must not leave the last accounts unclaimed.
        IReadOnlyList<AccountClaimResult> claims =
            await ClaimOnAccountsAsync(manager, usernames, games, CancellationToken.None).ConfigureAwait(false);

        return Results.Ok(new ClaimAllResult(claims));
    }

    /// <summary>
    /// Auto-claim after a sweep. A running account gets the whole list every
    /// sweep, so a failed claim is retried. A stopped account costs a Steam
    /// logon, so it gets one only when the list holds a game it can take that
    /// it was not offered yet; a game counts as offered once a claim reached
    /// Steam, so a logon that failed is retried at the next sweep.
    /// </summary>
    public static async Task<IReadOnlyList<AccountClaimResult>> AutoClaimAsync(
        IFreeLicenseClaimer manager,
        IEnumerable<string> usernames,
        AutoClaimOffers offers,
        IReadOnlyList<FreeGame> games,
        CancellationToken cancellationToken)
    {
        uint[] claimable = [.. ClaimableAppIds(games)];
        HashSet<string> running = new(manager.RunningUsernames, StringComparer.OrdinalIgnoreCase);
        string[] due =
        [
            .. usernames.Where(username =>
                running.Contains(username) || offers.HasNew(username, claimable.Except(manager.RemovedByOwner(username)))),
        ];

        IReadOnlyList<AccountClaimResult> claims =
            await ClaimOnAccountsAsync(manager, due, games, cancellationToken).ConfigureAwait(false);

        // Running accounts too, so one that stops later is not logged on for the same games.
        // A game past the hourly budget was not offered: the next sweep tries it again.
        foreach (AccountClaimResult claim in claims.Where(claim => ReachedSteam(claim.Result)))
        {
            offers.MarkOffered(claim.Username, claimable.Except(claim.Result.Waiting ?? []));
        }

        return claims;
    }

    /// <summary>
    /// <see cref="ClaimAsync"/> on each account, one after another: Steam
    /// rate-limits license requests. A stopped account claims in a claim-only
    /// session; one that cannot gets its reason as its result, and the next goes on.
    /// </summary>
    public static async Task<IReadOnlyList<AccountClaimResult>> ClaimOnAccountsAsync(
        IFreeLicenseClaimer manager,
        IReadOnlyList<string> usernames,
        IReadOnlyList<FreeGame> games,
        CancellationToken cancellationToken)
    {
        List<AccountClaimResult> claims = [];

        foreach (string username in usernames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FreeLicenseResult result =
                await ClaimOnAccountAsync(manager, username, games, cancellationToken).ConfigureAwait(false);
            claims.Add(new AccountClaimResult(username, result));
        }

        return claims;
    }

    /// <summary>
    /// <see cref="ClaimAsync"/> while the account has a session. A stopped
    /// account whose last read library leaves nothing it can take is not
    /// logged on at all; an unknown library is tried.
    /// </summary>
    private static async Task<FreeLicenseResult> ClaimOnAccountAsync(
        IFreeLicenseClaimer manager,
        string username,
        IReadOnlyList<FreeGame> games,
        CancellationToken cancellationToken)
    {
        bool running = manager.RunningUsernames.Contains(username, StringComparer.OrdinalIgnoreCase);

        if (!running && manager.KnownOwnedAmong(username, ListedAppIds(games)) is { } library
            && !ClaimableAppIds(games)
                .Except(library)
                .Except(NeedsBaseGame(games, library))
                .Except(manager.RemovedByOwner(username))
                .Any())
        {
            return NothingLeft(username, games, library);
        }

        return await manager
            .WithClaimSessionAsync(username, () => ClaimAsync(manager, username, games), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>What a claim comes to when <paramref name="library"/> already holds every listed game the account can take.</summary>
    private static FreeLicenseResult NothingLeft(string username, IReadOnlyList<FreeGame> games, IReadOnlyList<uint> library)
    {
        uint[] needsBaseGame = NeedsBaseGame(games, library);
        uint[] owned = [.. games.Select(game => game.AppId).Where(library.Contains).Distinct()];
        bool anyStoreOnly = games.Any(game => game.AppId > 0 && IsStoreOnly(game) && !library.Contains(game.AppId));

        return Summarize(
            username,
            games,
            owned,
            new FreeLicenseResult(!anyStoreOnly, [], "Nothing to claim", Ungranted: [], AlreadyOwned: owned, NeedsBaseGame: needsBaseGame));
    }

    /// <summary>Whether Steam saw the claim: one it never saw (no session, not logged on) has no per-game outcome.</summary>
    private static bool ReachedSteam(FreeLicenseResult result) => result.Ok || result.Ungranted is not null;

    /// <summary>The listed games and the base games of the listed DLC: what the library is asked about.</summary>
    private static uint[] ListedAppIds(IReadOnlyList<FreeGame> games) =>
        [.. games.Select(game => game.AppId).Concat(BaseAppIds(games)).Where(appId => appId > 0).Distinct()];

    /// <summary>The listed games an account session can claim: every one but store-only promotions.</summary>
    private static IEnumerable<uint> ClaimableAppIds(IReadOnlyList<FreeGame> games) =>
        games.Where(game => game.AppId > 0 && !IsStoreOnly(game)).Select(game => game.AppId).Distinct();

    /// <summary>The listed games, plus which of them each running account already owns.</summary>
    private static async Task<FreeGamesResponse> ResponseAsync(
        FreeGamesWatcher watcher,
        IFreeLicenseClaimer manager,
        IReadOnlyList<FreeGame> games)
    {
        // Base games ride along so the page can tell a DLC the account cannot take yet.
        IReadOnlyDictionary<string, IReadOnlyList<uint>> owned = games.Count == 0
            ? new Dictionary<string, IReadOnlyList<uint>>()
            : await manager.OwnedAppsAsync(ListedAppIds(games), FreePackages(games)).ConfigureAwait(false);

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
        // One read of the whole listing: the base-game check uses it, and the manager remembers it for when the account is stopped.
        IReadOnlyDictionary<string, IReadOnlyList<uint>> owned =
            await manager.OwnedAppsAsync(ListedAppIds(games), FreePackages(games)).ConfigureAwait(false);
        uint[] needsBaseGame = NeedsBaseGame(games, owned.GetValueOrDefault(username));
        uint[] requested = games
            .Where(game => !IsStoreOnly(game))
            .Select(game => game.AppId)
            .Where(appId => appId > 0)
            .Except(needsBaseGame)
            .Except(manager.RemovedByOwner(username))
            .ToArray();

        if (requested.Length == 0)
        {
            bool anyStoreOnly = games.Any(game => game.AppId > 0 && IsStoreOnly(game));
            FreeLicenseResult nothing = new(false, [], "Nothing to claim", []);

            // Skipping a DLC that needs its base game is no failure; a store-only promotion still is.
            return anyStoreOnly || needsBaseGame.Length > 0
                ? Summarize(
                    username,
                    games,
                    requested,
                    nothing with { Ok = !anyStoreOnly, Ungranted = [], NeedsBaseGame = needsBaseGame })
                : nothing;
        }

        // A request Steam never saw (account stopped, not logged on) carries no
        // per-game outcome, only its own reason: explaining each game would hide it.
        return await RequestWithinBudgetAsync(
            manager,
            username,
            requested,
            owned.GetValueOrDefault(username) ?? [],
            FreePackages(games),
            (sent, result) => ReachedSteam(result)
                ? Summarize(username, games, sent, result with { NeedsBaseGame = needsBaseGame })
                : result).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks Steam for the licenses of <paramref name="appIds"/> on a running
    /// account (the account page's claim): never one the owner removed, owned
    /// apps cost nothing, and what the hourly budget cannot take waits.
    /// </summary>
    public static async Task<FreeLicenseResult> ClaimAppsAsync(
        IFreeLicenseClaimer manager,
        string username,
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint> freePackages)
    {
        uint[] requested = [.. appIds.Except(manager.RemovedByOwner(username))];

        if (requested.Length == 0)
        {
            return new FreeLicenseResult(false, [], "Nothing to claim: no app id, or the owner removed these licenses");
        }

        if (!manager.RunningUsernames.Contains(username, StringComparer.OrdinalIgnoreCase))
        {
            return new FreeLicenseResult(false, [], "Account is not running — start it first");
        }

        IReadOnlyDictionary<string, IReadOnlyList<uint>> owned =
            await manager.OwnedAppsAsync(requested, freePackages).ConfigureAwait(false);

        return await RequestWithinBudgetAsync(
            manager, username, requested, owned.GetValueOrDefault(username) ?? [], freePackages, (_, result) => result).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests what fits the account's hourly budget; the rest comes back as
    /// <c>Waiting</c>, or nothing is asked when the budget is used up.
    /// </summary>
    private static async Task<FreeLicenseResult> RequestWithinBudgetAsync(
        IFreeLicenseClaimer manager,
        string username,
        uint[] requested,
        IReadOnlyList<uint> library,
        IReadOnlyDictionary<uint, uint> freePackages,
        Func<uint[], FreeLicenseResult, FreeLicenseResult> summarize)
    {
        uint[] sent = WithinBudget(manager, username, requested, library);
        uint[] waiting = [.. requested.Except(sent)];

        if (waiting.Length > 0 && sent.All(library.Contains))
        {
            return new FreeLicenseResult(
                false,
                [],
                $"This hour's {LicenseBudget.PerHour} license requests are used — the free games go out next hour");
        }

        FreeLicenseResult summary = summarize(
            sent, await manager.RequestFreeLicensesAsync(username, sent, freePackages).ConfigureAwait(false));

        return waiting.Length == 0
            ? summary
            : summary with
            {
                Message = $"{summary.Message}; {waiting.Length} more go out with next hour's license budget",
                Waiting = waiting,
            };
    }

    /// <summary>
    /// The requested games that fit the account's hourly license budget, shared
    /// with the free-DLC claimer, which leaves room for them. Owned games cost no request, so they always fit.
    /// </summary>
    private static uint[] WithinBudget(IFreeLicenseClaimer manager, string username, uint[] requested, IReadOnlyList<uint> library)
    {
        uint[] notOwned = [.. requested.Except(library)];
        HashSet<uint> waiting = [.. notOwned.Skip(manager.TakeLicenseRequests(username, notOwned.Length))];
        return [.. requested.Where(appId => !waiting.Contains(appId))];
    }

    /// <summary>
    /// The listed DLC whose base game <paramref name="library"/> lacks, and that
    /// it does not hold itself. Empty when the library is unknown (null): every
    /// DLC is tried then.
    /// </summary>
    private static uint[] NeedsBaseGame(IReadOnlyList<FreeGame> games, IReadOnlyList<uint>? library) =>
        library is null
            ? []
            : [.. games
                .Where(game => game.AppId > 0 && game.BaseAppId is > 0 && !IsStoreOnly(game))
                .Where(game => !library.Contains(game.BaseAppId ?? 0) && !library.Contains(game.AppId))
                .Select(game => game.AppId)
                .Distinct()];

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
