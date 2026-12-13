using System.Globalization;
using Presence.Accounts;
using Presence.Security;
using Presence.Steam.Progress;
using Presence.Users;

namespace Presence.Api;

/// <summary>The account named in the route, with what resolves it to its live session.</summary>
internal sealed record ProgressAccountRoute(string Username, IAccountRepository Repository, IProgressAccounts Accounts);

internal sealed record DiscoveryToggle(bool Enabled);

/// <summary>
/// Level and badges, privacy, the discovery queue and live player counts. A
/// route that needs the live session answers 409 for a stopped account, 404 for
/// an unknown one and 502 when Steam does not answer.
/// </summary>
internal static class ProgressEndpoints
{
    public static void MapProgressEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts/{username}");

        // Roles: Visitor (level, XP and card sets are public profile data).
        group.MapGet("/progress", (
            [AsParameters] ProgressAccountRoute route,
            ProgressReader reader,
            CancellationToken cancellationToken) =>
            WithLiveAccountAsync(route, async account =>
                await reader.ReadAsync(account, cancellationToken).ConfigureAwait(false) is { } report
                    ? Results.Ok(report)
                    : SteamDidNotAnswer("the level")))
            .RequireRole(Role.Visitor);

        // Roles: Operator+ (which parts of the profile are private is sensitive).
        group.MapGet("/privacy", ([AsParameters] ProgressAccountRoute route) =>
            WithLiveAccountAsync(route, async account =>
                await account.GetPrivacySettingsAsync().ConfigureAwait(false) is { } settings
                    ? Results.Ok(PrivacyAudit.Build(settings))
                    : SteamDidNotAnswer("the privacy settings")))
            .RequireRole(Role.Operator);

        // Roles: Visitor (the opt-in state and the last run only).
        group.MapGet("/discovery-queue", ([AsParameters] ProgressAccountRoute route, DiscoveryQueue queue) =>
            route.Repository.Find(route.Username) is { } account
                ? Results.Ok(queue.StateOf(account.Username))
                : Results.NotFound())
            .RequireRole(Role.Visitor);

        // Roles: Operator (acts on the Steam account).
        group.MapPut("/discovery-queue", async (
            [AsParameters] ProgressAccountRoute route,
            DiscoveryToggle toggle,
            DiscoveryQueue queue) =>
        {
            if (route.Repository.Find(route.Username) is not { } account)
            {
                return Results.NotFound();
            }

            await queue.SetEnabledAsync(account.Username, toggle.Enabled).ConfigureAwait(false);
            return Results.Ok(queue.StateOf(account.Username));
        }).RequireRole(Role.Operator);

        // Roles: Operator (acts on the Steam account). Admin here: the UI gates it with the other write tools.
        group.MapPost("/discovery-queue/clear", (
            [AsParameters] ProgressAccountRoute route,
            DiscoveryQueue queue,
            IHostApplicationLifetime lifetime) =>
            // Not the request's token: a bounded run finishes even if the page is closed.
            WithLiveAccountAsync(route, async account =>
                await queue.ClearAsync(account, lifetime.ApplicationStopping).ConfigureAwait(false) switch
                {
                    (ClearOutcome.Cleared, { } run) => Results.Ok(run),
                    (ClearOutcome.AlreadyClearing, _) => Results.Conflict(new { error = "this account's queue is already being cleared" }),
                    _ => SteamDidNotAnswer("the discovery queue"),
                }))
            .RequireRole(Role.Admin);

        // Roles: Visitor (public Steam data, no account).
        app.MapGet("/api/player-counts", async (string? appids, PlayerCounts counts) =>
            ParseAppIds(appids) is { } ids
                ? Results.Ok(new
                {
                    counts = (await counts.GetAsync(ids).ConfigureAwait(false))
                        .ToDictionary(entry => entry.Key.ToString(CultureInfo.InvariantCulture), entry => entry.Value),
                })
                : Results.BadRequest(new { error = $"appids must be 1 to {PlayerCounts.MaxBatch} comma-separated app ids" }))
            .RequireRole(Role.Visitor);
    }

    /// <summary>"730,570" as app ids; null when empty, malformed or over <see cref="PlayerCounts.MaxBatch"/>.</summary>
    public static IReadOnlyList<uint>? ParseAppIds(string? text)
    {
        string[] parts = (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<uint> ids = [];

        foreach (string part in parts)
        {
            if (!uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out uint appId) || appId == 0)
            {
                return null;
            }

            ids.Add(appId);
        }

        return ids.Count is > 0 and <= PlayerCounts.MaxBatch ? ids : null;
    }

    private static async Task<IResult> WithLiveAccountAsync(
        ProgressAccountRoute route,
        Func<IProgressAccount, Task<IResult>> action)
    {
        if (route.Repository.Find(route.Username) is not { } account)
        {
            return Results.NotFound();
        }

        return route.Accounts.FindProgress(account.Username) is { } live
            ? await action(live).ConfigureAwait(false)
            : Results.Conflict(new { error = $"{account.Username} is not running" });
    }

    private static IResult SteamDidNotAnswer(string what) =>
        Results.Json(new { error = $"Steam did not answer for {what} — try again later" }, statusCode: StatusCodes.Status502BadGateway);
}
