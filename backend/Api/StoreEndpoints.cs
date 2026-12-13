using Presence.Accounts;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam.Insights;
using Presence.Steam;
using Presence.Users;
using SteamKit2;

namespace Presence.Api;

/// <summary>One account's store side, as its page shows it.</summary>
/// <param name="Country">Store country code (e.g. FR), null until read once from a live session.</param>
/// <param name="Live">The account has a logged-on session: removals and lookups can run now.</param>
/// <param name="Claimed">Licenses Presence added, newest first: the only ones it offers to remove.</param>
internal sealed record StoreOverview(string? Country, bool Live, IReadOnlyList<ClaimedLicense> Claimed, FreeDlcStatus FreeDlc);

internal sealed record RemoveLicensesRequest(uint[]? AppIds);

/// <param name="Failed">App id → why Steam did not remove it.</param>
internal sealed record RemoveLicensesResult(IReadOnlyList<uint> Removed, IReadOnlyDictionary<uint, string> Failed, string Message);

/// <summary>
/// The store region, the free DLC of the owned games and the licenses Presence
/// added, which the owner can remove again.
/// </summary>
internal static class StoreEndpoints
{
    public const int MaxRemovals = 50;

    public static void MapStoreEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts/{username}");

        // Role: Operator — the store region and the licenses Presence added.
        group.MapGet("/store", OverviewAsync).RequireRole(Role.Operator);

        // Role: Admin — both change the account's library on Steam.
        group.MapPost("/free-dlc", ClaimFreeDlcAsync).RequireRole(Role.Admin);
        group.MapPost("/claimed-licenses/remove", RemoveAsync).RequireRole(Role.Admin);
    }

    private static async Task<IResult> OverviewAsync(
        string username,
        IAccountRepository repository,
        IStoreSessions stores,
        StoreLedger ledger,
        FreeDlcClaimer freeDlc,
        FreeGamesWatcher freeGames)
    {
        if (repository.Find(username) is not { } account)
        {
            return Results.NotFound();
        }

        IStoreSession? store = stores.FindStore(account.Username);

        // One Steam call per session at most: the session keeps the country.
        if (store is not null && await store.GetCountryAsync().ConfigureAwait(false) is { } country)
        {
            ledger.SetCountry(account.Username, country);
        }

        StoreAccount known = ledger.Get(account.Username);
        var listedNames = freeGames.Current.DistinctBy(game => game.AppId).ToDictionary(game => game.AppId, game => game.Name);
        ClaimedLicense[] claimed =
        [
            .. known.Claimed.Select(license => license.Name is null
                ? license with { Name = listedNames.GetValueOrDefault(license.AppId) }
                : license),
        ];

        return Results.Ok(new StoreOverview(known.Country, store is not null, claimed, freeDlc.Status(account.Username)));
    }

    private static async Task<IResult> ClaimFreeDlcAsync(string username, IAccountRepository repository, FreeDlcClaimer freeDlc)
    {
        if (repository.Find(username) is not { } account)
        {
            return Results.NotFound();
        }

        // Not the request's token: a page closed half-way must not cut a claim short.
        FreeLicenseResult result = await freeDlc.ClaimAsync(account.Username, CancellationToken.None).ConfigureAwait(false);

        return result.Ok ? Results.Ok(result) : Results.BadRequest(new { error = result.Message });
    }

    private static async Task<IResult> RemoveAsync(
        string username,
        RemoveLicensesRequest request,
        IAccountRepository repository,
        IStoreSessions stores,
        ILiveAccounts liveAccounts,
        StoreLedger ledger)
    {
        if (repository.Find(username) is not { } account)
        {
            return Results.NotFound();
        }

        uint[] appIds = [.. (request.AppIds ?? []).Where(appId => appId > 0).Distinct()];

        if (appIds.Length is 0 or > MaxRemovals)
        {
            return Results.BadRequest(new { error = $"pick between 1 and {MaxRemovals} licenses to remove" });
        }

        // Never a license Presence did not add: the owner may have bought it.
        if (ledger.NotClaimed(account.Username, appIds) is [uint first, ..])
        {
            return Results.BadRequest(new { error = $"Presence did not add app {first}: only licenses it claimed can be removed" });
        }

        if (liveAccounts.FindLive(account.Username) is not { } live || stores.FindStore(account.Username) is not { } store)
        {
            return Results.Conflict(new { error = $"{account.Username} is not running — start it to remove licenses" });
        }

        RemoveLicensesResult result = await CancelAsync(store, appIds).ConfigureAwait(false);
        Report(live, ledger.Get(account.Username), result);
        ledger.MarkRemoved(account.Username, [.. result.Removed]);

        return result.Removed.Count > 0
            ? Results.Ok(result)
            : Results.Json(new { error = result.Message }, statusCode: StatusCodes.Status502BadGateway);
    }

    /// <summary>One request per license, one after another: Steam rate-limits license changes.</summary>
    private static async Task<RemoveLicensesResult> CancelAsync(IStoreSession store, uint[] appIds)
    {
        List<uint> removed = [];
        Dictionary<uint, string> failed = [];

        foreach (uint appId in appIds)
        {
            EResult answer = await store.CancelLicenseAsync(appId).ConfigureAwait(false);

            if (answer == EResult.OK)
            {
                removed.Add(appId);
            }
            else
            {
                failed[appId] = answer == EResult.Timeout ? "Steam did not answer in time" : $"Steam refused it ({answer})";
            }
        }

        string message = removed.Count > 0
            ? $"Removed {removed.Count} license(s)" + (failed.Count > 0 ? $"; {failed.Count} not removed" : string.Empty)
            : $"Nothing removed — {string.Join("; ", failed.Values.Distinct())}";

        return new RemoveLicensesResult(removed, failed, message);
    }

    /// <summary>The activity log and Discord hear about what Steam removed and what it refused.</summary>
    private static void Report(ILiveAccount live, StoreAccount known, RemoveLicensesResult result)
    {
        var names = known.Claimed.ToDictionary(license => license.AppId, license => license.Name);
        string NameOf(uint appId) => names.GetValueOrDefault(appId) ?? $"App {appId}";

        if (result.Removed.Count > 0)
        {
            string removed = string.Join(", ", result.Removed.Select(NameOf));
            live.AddEvent("info", $"License removed — {removed}");
            live.Notify(
                "Licenses removed",
                "Licenses Presence had added were removed from the account; each can come back only while it is still free.",
                DiscordNotifier.Pink,
                [("Removed", FieldText(result.Removed.Select(NameOf)))]);
        }

        if (result.Failed.Count > 0)
        {
            live.AddEvent(
                "warning",
                $"License not removed — {string.Join("; ", result.Failed.Select(failure => $"{NameOf(failure.Key)} — {failure.Value}"))}");
        }
    }

    /// <summary>Ten names at most, so the Discord field stays under its length limit.</summary>
    private static string FieldText(IEnumerable<string> names)
    {
        string[] all = [.. names];
        return string.Join(", ", all.Take(10)) + (all.Length > 10 ? $" (+{all.Length - 10})" : string.Empty);
    }
}
