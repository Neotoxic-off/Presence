using System.Security.Claims;
using System.Text.Json;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Security;
using Presence.Steam;
using Presence.Steam.Insights;
using Presence.Users;

namespace Presence.Api;

internal static class AccountEndpoints
{
    private static readonly JsonSerializerOptions StreamJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Why a start or delete waits: the account is logged on briefly to claim free games.</summary>
    private const string ClaimingNow = "Claiming free games, try again in a moment";

    public const string OnlineStatusError = "onlineStatus must be auto, online, away, invisible or offline";

    public static void MapAccountEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts");

        // Server-sent events: pushes the account list on change (1s scan) and
        // resends it every 15s as a keepalive, so the UI needs no polling. The
        // session is checked again on every scan: a sign-out, a role change or an
        // unlinked account takes effect within a second, not at the next reconnect.
        group.MapGet("/stream", async (
            HttpContext context,
            IAccountRepository repository,
            PresenceManager manager,
            SessionStore sessions,
            ApiTokenStore tokens) =>
        {
            context.Response.Headers.Append("Content-Type", "text/event-stream");
            context.Response.Headers.Append("Cache-Control", "no-cache");

            string? previous = null;
            int ticksSinceWrite = 0;

            try
            {
                while (!context.RequestAborted.IsCancellationRequested
                    && SessionAuthenticationHandler.Recheck(context.Request, sessions, tokens) is { } principal)
                {
                    var scope = AccountScope.Of(principal);
                    string json = JsonSerializer.Serialize(ViewOf(repository, manager, scope), StreamJsonOptions);

                    if (json != previous || ticksSinceWrite >= 15)
                    {
                        previous = json;
                        ticksSinceWrite = 0;
                        await context.Response.WriteAsync($"data: {json}\n\n", context.RequestAborted).ConfigureAwait(false);
                        await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
                    }
                    else
                    {
                        ticksSinceWrite++;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(1), context.RequestAborted).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // client disconnected
            }
        }).RequireRole(Role.Visitor);

        group.MapGet("/", (IAccountRepository repository, PresenceManager manager, ClaimsPrincipal user) =>
            Results.Ok(ViewOf(repository, manager, AccountScope.Of(user))))
            .RequireRole(Role.Visitor);

        group.MapPut("/{username}", async (
            string username,
            UpdateAccountRequest request,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            AccountRecord? existing = repository.Find(username);

            if (existing is null)
            {
                return Results.NotFound();
            }

            if (!CustomGameTitle.TryNormalize(request.CustomGameTitle, out string? customTitle))
            {
                return Results.BadRequest(new { error = CustomGameTitle.Error });
            }

            OnlineStatus? onlineStatus = ParseOnlineStatus(request.OnlineStatus);

            if (request.OnlineStatus is not null && onlineStatus is null)
            {
                return Results.BadRequest(new { error = OnlineStatusError });
            }

            // An explicit appId of 0 removes the announced game. The first extra
            // takes its place when there is one, so dropping the main game does
            // not silently discard the others; with none left the account goes
            // back to "no game configured" and its worker stops.
            uint newAppId = request.AppId switch
            {
                > 0 => request.AppId.Value,
                0 => (request.ExtraAppIds ?? existing.ExtraAppIds.ToArray())
                    .FirstOrDefault(appId => appId > 0),
                _ => existing.AppId,
            };

            // Keep the stored game name only while it still matches the app id;
            // a raw numeric app id change without a name clears it.
            string? newGameName = NullIfEmpty(request.GameName)
                ?? (newAppId == existing.AppId ? existing.GameName : null);

            uint[] newExtraAppIds = request.ExtraAppIds is null
                ? existing.ExtraAppIds.Where(id => id != newAppId).ToArray()
                : SanitizeExtraAppIds(request.ExtraAppIds, newAppId);

            // Goals are kept per app: an untouched request keeps the stored map
            // (minus games that are no longer announced), a sent one replaces it.
            Dictionary<uint, double> newGoals = GoalSanitizer.Sanitize(
                request.GoalHoursByApp
                    ?? existing.GoalHoursByApp.ToDictionary(pair => pair.Key, pair => pair.Value),
                request.GoalHours,
                newAppId,
                newExtraAppIds,
                // Only when the client sent no map: a map that drops the primary
                // app is an explicit "no goal", not a missing legacy value.
                legacyGoalHours: request.GoalHoursByApp is null ? existing.GoalHours : null);

            AccountRecord updated = existing with
            {
                AppId = newAppId,
                ExtraAppIds = newExtraAppIds,
                GameName = newGameName,
                AutoStart = request.AutoStart ?? existing.AutoStart,
                HumanizeHoursPerDay = request.HumanizeHours is { } humanize
                    ? Math.Clamp(humanize, 0, 20)
                    : existing.HumanizeHoursPerDay,
                Profile = ParseProfile(request.Profile) ?? existing.Profile,
                RichPresence = request.RichPresence is null
                    ? existing.RichPresence
                    : SanitizeRichPresence(request.RichPresence),
                GoalHours = newGoals.GetValueOrDefault(newAppId),
                GoalHoursByApp = newGoals,
                // Absent keeps the title, sent-but-blank turns it off.
                CustomGameTitle = request.CustomGameTitle is null ? existing.CustomGameTitle : customTitle,
                FarmCards = request.FarmCards ?? existing.FarmCards,
                OnlineStatus = onlineStatus ?? existing.OnlineStatus,
                IncludeMessageText = request.IncludeMessageText ?? existing.IncludeMessageText,
            };

            repository.Upsert(updated);

            // Push the change into the live session: swapping the announced game
            // in place avoids a stop/start, which would cost a full Steam relogon.
            await manager.ApplyUpdateAsync(updated).ConfigureAwait(false);

            return Results.Ok(AccountDto.From(updated, manager.GetSnapshot(updated)));
        }).RequireRole(Role.Operator);

        group.MapDelete("/{username}", async (
            string username,
            IAccountRepository repository,
            PresenceManager manager,
            UserStore users,
            LinkHistory links,
            PerAccountStore<CredentialTimes> credentials) =>
        {
            if (repository.Find(username) is null)
            {
                return Results.NotFound();
            }

            if (!await manager.DeleteAsync(username).ConfigureAwait(false))
            {
                return Results.Conflict(new { error = ClaimingNow });
            }

            repository.Delete(username);
            users.UnlinkAccount(username);
            await links.ForgetAsync(username).ConfigureAwait(false);
            await credentials.RemoveAsync(username).ConfigureAwait(false);
            return Results.NoContent();
        })
        .RequireRole(Role.Admin)
        .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);

        group.MapPost("/{username}/start", (
            string username,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            AccountRecord? account = repository.Find(username);

            if (account is null)
            {
                return Results.NotFound();
            }

            if (account.AppId == 0)
            {
                return Results.BadRequest(new { error = "no game configured — pick one from the catalog first" });
            }

            if (manager.Start(username))
            {
                return Results.Ok();
            }

            return manager.IsClaiming(username) ? Results.Conflict(new { error = ClaimingNow }) : Results.NotFound();
        }).RequireRole(Role.Operator);

        // Spaced out like at start-up: Steam limits logons from one address.
        group.MapPost("/start-all", (PresenceManager manager, IHostApplicationLifetime lifetime) =>
            Results.Accepted(value: new { starting = manager.StartAll(lifetime.ApplicationStopping) }))
            .RequireRole(Role.Operator);

        group.MapPost("/stop-all", async (PresenceManager manager) =>
            {
                await manager.StopAllWorkersAsync().ConfigureAwait(false);
                return Results.NoContent();
            })
            .RequireRole(Role.Operator);

        group.MapPost("/{username}/stop", async (string username, PresenceManager manager) =>
            await manager.StopAsync(username).ConfigureAwait(false) ? Results.Ok() : Results.NotFound())
            .RequireRole(Role.Operator);

        group.MapPost("/{username}/pause", (string username, PresenceManager manager) =>
            manager.SetManualPause(username, true) ? Results.Ok() : Results.NotFound())
            .RequireRole(Role.Operator);

        group.MapPost("/{username}/resume", (string username, PresenceManager manager) =>
            manager.SetManualPause(username, false) ? Results.Ok() : Results.NotFound())
            .RequireRole(Role.Operator);

        // Full achievement list, easiest first. Lives outside the SSE frame,
        // which only carries the counts and the pinned one.
        group.MapGet("/{username}/achievements", (
            string username,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            AccountRecord? account = repository.Find(username);

            if (account is null)
            {
                return Results.NotFound();
            }

            IReadOnlyList<AchievementInfo> achievements = manager.GetAchievements(username);

            return Results.Ok(new AchievementListResponse(
                achievements.Count > 0,
                manager.IsRunning(username),
                account.PinnedAchievement,
                achievements));
        }).RequireRole(Role.Visitor);

        group.MapPost("/{username}/pin", (
            string username,
            PinAchievementRequest request,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            AccountRecord? account = repository.Find(username);

            if (account is null)
            {
                return Results.NotFound();
            }

            AccountRecord updated = account with { PinnedAchievement = NullIfEmpty(request.ApiName) };
            repository.Upsert(updated);

            return Results.Ok(AccountDto.From(updated, manager.GetSnapshot(updated)));
        }).RequireRole(Role.Operator);

        // Claims the free-to-play licenses of the announced games (or of the
        // ids passed in the body) on the live session.
        group.MapPost("/{username}/licenses", async (
            string username,
            FreeLicenseRequest? request,
            IAccountRepository repository,
            IFreeLicenseClaimer manager,
            FreeGamesWatcher freeGames) =>
        {
            AccountRecord? account = repository.Find(username);

            if (account is null)
            {
                return Results.NotFound();
            }

            uint[] appIds = (request?.AppIds is { Length: > 0 } requested
                    ? requested
                    : [account.AppId, .. account.ExtraAppIds])
                .Where(appId => appId > 0)
                .Distinct()
                .ToArray();

            // Like every claim path: never a license the owner removed, and within the shared hourly budget.
            // A giveaway spotted by the sweep carries its free package, which
            // lets the worker claim it on the store when the session refuses it.
            FreeLicenseResult result = await FreeGamesEndpoints.ClaimAppsAsync(
                manager, username, appIds, FreeGamesEndpoints.FreePackages(freeGames.Current)).ConfigureAwait(false);

            return result.Ok
                ? Results.Ok(result)
                : Results.BadRequest(new { error = result.Message });
        }).RequireRole(Role.Operator);

        app.MapGet("/api/events", (int? limit, PresenceManager manager, ClaimsPrincipal user) =>
        {
            var scope = AccountScope.Of(user);
            int count = Math.Max(1, limit ?? 50);

            // Filtered before the limit, so a visitor still gets up to `limit` lines of their own.
            return Results.Ok(manager.GetRecentEvents(scope.IsLimited ? int.MaxValue : count)
                .Where(activity => scope.Includes(activity.Username)
                    && !(scope.IsLimited && VisitorRedaction.IsSensitive(activity.Message)))
                .Take(count));
        }).RequireRole(Role.Visitor);
    }

    /// <summary>The accounts <paramref name="scope"/> may see: full for operators and admins, the visitor allowlist otherwise.</summary>
    private static object ViewOf(IAccountRepository repository, PresenceManager manager, AccountScope scope)
    {
        IEnumerable<AccountRecord> visible = repository.GetAll().Where(account => scope.Includes(account.Username));

        return scope.IsLimited
            ? (object)visible.Select(account => VisitorAccountDto.From(account, manager.GetSnapshot(account))).ToList()
            : visible.Select(account => AccountDto.From(account, manager.GetSnapshot(account))).ToList();
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static uint[] SanitizeExtraAppIds(uint[]? appIds, uint primaryAppId) =>
        (appIds ?? [])
            .Where(id => id > 0 && id != primaryAppId)
            .Distinct()
            .Take(30)
            .ToArray();

    /// <summary>By name only: Enum.TryParse would also take "7" or "Human,Nerd" and store a value no schedule knows.</summary>
    private static BehaviorProfile? ParseProfile(string? profile) =>
        Enum.GetValues<BehaviorProfile>()
            .Where(value => string.Equals(value.ToString(), profile?.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(value => (BehaviorProfile?)value)
            .FirstOrDefault();

    /// <summary>By name only, like <see cref="ParseProfile"/>.</summary>
    private static OnlineStatus? ParseOnlineStatus(string? status) =>
        Enum.GetValues<OnlineStatus>()
            .Where(value => string.Equals(value.ToString(), status?.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(value => (OnlineStatus?)value)
            .FirstOrDefault();

    private static Dictionary<string, string>? SanitizeRichPresence(Dictionary<string, string>? pairs)
    {
        var cleaned = pairs?
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim());

        return cleaned is { Count: > 0 } ? cleaned : null;
    }
}
