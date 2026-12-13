using Presence.Accounts;
using Presence.Security;
using Presence.Steam.Insights;
using Presence.Users;

namespace Presence.Api;

/// <summary>The account named in the route, with what resolves it to its live session.</summary>
internal sealed record LiveAccountRoute(string Username, IAccountRepository Repository, ILiveAccounts Accounts);

/// <summary>
/// Read-outs that need the account's live Steam session: security, Points
/// Shop, inventory and family. A stopped account answers 409, an unknown one
/// 404, and a Steam call that does not answer 502.
/// </summary>
internal static class InsightsEndpoints
{
    public static void MapInsightsEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts/{username}");

        group.MapGet("/security", ([AsParameters] LiveAccountRoute route) =>
            WithLiveAccountAsync(route, async account =>
                await AccountSecurity.ReadAsync(account).ConfigureAwait(false) is { } report
                    ? Results.Ok(report)
                    : SteamDidNotAnswer("sign-ins")))
            .RequireRole(Role.Operator);

        group.MapPost("/security/sessions/{id}/revoke", ([AsParameters] LiveAccountRoute route, string id) =>
            WithLiveAccountAsync(route, async account =>
                await AccountSecurity.RevokeAsync(account, id).ConfigureAwait(false) switch
                {
                    RevokeOutcome.Revoked => Results.NoContent(),
                    RevokeOutcome.UnknownSession => Results.NotFound(new { error = "no such session" }),
                    RevokeOutcome.PresenceSession => Results.BadRequest(new
                    {
                        error = "refusing: this may be the session Presence itself uses, and revoking it would cut Presence off",
                    }),
                    _ => SteamDidNotAnswer("the revoke"),
                }))
            .RequireRole(Role.Admin);

        group.MapGet("/points", ([AsParameters] LiveAccountRoute route, PointsShop shop) =>
            WithLiveAccountAsync(route, async account =>
                await shop.ReadAsync(account).ConfigureAwait(false) is { } points
                    ? Results.Ok(points)
                    : SteamDidNotAnswer("the Points Shop")))
            .RequireRole(Role.Operator);

        group.MapPost("/points/claim", ([AsParameters] LiveAccountRoute route, PointsShop shop) =>
            WithLiveAccountAsync(route, async account =>
                await shop.ClaimAsync(account).ConfigureAwait(false) is { } claim
                    ? Results.Ok(claim)
                    : SteamDidNotAnswer("the Points Shop")))
            .RequireRole(Role.Operator);

        group.MapGet("/inventory", (
            [AsParameters] LiveAccountRoute route,
            InventoryValuation inventory,
            CancellationToken cancellationToken) =>
            WithLiveAccountAsync(route, async account =>
                await inventory.ReadAsync(account, cancellationToken).ConfigureAwait(false) is { } report
                    ? Results.Ok(report)
                    : SteamDidNotAnswer("the inventory")))
            .RequireRole(Role.Operator);

        group.MapGet("/family", ([AsParameters] LiveAccountRoute route) =>
            WithLiveAccountAsync(route, async account =>
                await FamilySharing.ReadAsync(account).ConfigureAwait(false) is { } family
                    ? Results.Ok(family)
                    : SteamDidNotAnswer("the family")))
            .RequireRole(Role.Operator);
    }

    /// <summary>Runs <paramref name="action"/> on the account's live session: 404 when unknown, 409 when stopped.</summary>
    public static async Task<IResult> WithLiveAccountAsync(
        LiveAccountRoute route,
        Func<ILiveAccount, Task<IResult>> action)
    {
        if (route.Repository.Find(route.Username) is not { } account)
        {
            return Results.NotFound();
        }

        return route.Accounts.FindLive(account.Username) is { } live
            ? await action(live).ConfigureAwait(false)
            : Results.Conflict(new { error = $"{account.Username} is not running" });
    }

    internal static IResult SteamDidNotAnswer(string what) =>
        Results.Json(new { error = $"Steam did not answer for {what} — try again later" }, statusCode: StatusCodes.Status502BadGateway);
}
