using System.Text.Json;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Steam;

namespace Presence.Api;

internal static class AccountEndpoints
{
    private static readonly JsonSerializerOptions StreamJsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapAccountEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts");

        // Server-sent events: pushes the account list on change (1s scan) and
        // resends it every 15s as a keepalive, so the UI needs no polling.
        group.MapGet("/stream", async (
            HttpContext context,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            context.Response.Headers.Append("Content-Type", "text/event-stream");
            context.Response.Headers.Append("Cache-Control", "no-cache");

            string? previous = null;
            int ticksSinceWrite = 0;

            try
            {
                while (!context.RequestAborted.IsCancellationRequested)
                {
                    var accounts = repository.GetAll()
                        .Select(account => AccountDto.From(account, manager.GetSnapshot(account)))
                        .ToList();

                    string json = JsonSerializer.Serialize(accounts, StreamJsonOptions);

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
        });

        group.MapGet("/", (IAccountRepository repository, PresenceManager manager) =>
        {
            IEnumerable<AccountDto> accounts = repository.GetAll()
                .Select(account => AccountDto.From(account, manager.GetSnapshot(account)));

            return Results.Ok(accounts);
        });

        group.MapPost("/", (CreateAccountRequest request, IAccountRepository repository, PresenceManager manager) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username))
            {
                return Results.BadRequest(new { error = "username is required" });
            }

            string username = request.Username.Trim();

            if (!AccountRecord.IsValidUsername(username))
            {
                return Results.BadRequest(new { error = AccountRecord.UsernameError });
            }

            if (!CustomGameTitle.TryNormalize(request.CustomGameTitle, out string? customTitle))
            {
                return Results.BadRequest(new { error = CustomGameTitle.Error });
            }

            if (repository.Find(username) is not null)
            {
                return Results.Conflict(new { error = $"account '{username}' already exists" });
            }

            // Accounts are created bare (credentials only); games are picked
            // afterwards from the catalog. AppId 0 = not configured yet.
            uint appId = request.AppId is > 0 ? request.AppId.Value : 0;

            uint[] extraAppIds = SanitizeExtraAppIds(request.ExtraAppIds, appId);
            Dictionary<uint, double> goals = GoalSanitizer.Sanitize(
                request.GoalHoursByApp, request.GoalHours, appId, extraAppIds);

            AccountRecord account = new()
            {
                Username = username,
                Password = NullIfEmpty(request.Password),
                GuardCode = NullIfEmpty(request.GuardCode),
                AppId = appId,
                ExtraAppIds = extraAppIds,
                GameName = NullIfEmpty(request.GameName),
                AutoStart = request.AutoStart ?? true,
                HumanizeHoursPerDay = Math.Clamp(request.HumanizeHours ?? 0, 0, 20),
                Profile = ParseProfile(request.Profile) ?? BehaviorProfile.Custom,
                RichPresence = SanitizeRichPresence(request.RichPresence),
                SharedSecret = NullIfEmpty(request.SharedSecret),
                DiscordWebhookUrl = ValidWebhook(request.DiscordWebhookUrl),
                GoalHours = goals.GetValueOrDefault(appId),
                GoalHoursByApp = goals,
                CustomGameTitle = customTitle,
            };

            repository.Upsert(account);

            return Results.Created(
                $"/api/accounts/{Uri.EscapeDataString(username)}",
                AccountDto.From(account, manager.GetSnapshot(account)));
        });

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
                Password = NullIfEmpty(request.Password) ?? existing.Password,
                GuardCode = request.GuardCode is null ? existing.GuardCode : NullIfEmpty(request.GuardCode),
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
                SharedSecret = NullIfEmpty(request.SharedSecret) ?? existing.SharedSecret,
                // Sent-but-empty clears the per-account webhook; absent keeps it.
                DiscordWebhookUrl = request.DiscordWebhookUrl is null
                    ? existing.DiscordWebhookUrl
                    : ValidWebhook(request.DiscordWebhookUrl),
                GoalHours = newGoals.GetValueOrDefault(newAppId),
                GoalHoursByApp = newGoals,
                // Absent keeps the title, sent-but-blank turns it off.
                CustomGameTitle = request.CustomGameTitle is null ? existing.CustomGameTitle : customTitle,
                FarmCards = request.FarmCards ?? existing.FarmCards,
            };

            repository.Upsert(updated);

            // Push the change into the live session: swapping the announced game
            // in place avoids a stop/start, which would cost a full Steam relogon.
            await manager.ApplyUpdateAsync(updated).ConfigureAwait(false);

            return Results.Ok(AccountDto.From(updated, manager.GetSnapshot(updated)));
        });

        group.MapDelete("/{username}", async (
            string username,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            if (repository.Find(username) is null)
            {
                return Results.NotFound();
            }

            await manager.DeleteAsync(username).ConfigureAwait(false);
            repository.Delete(username);
            return Results.NoContent();
        });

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

            return manager.Start(username) ? Results.Ok() : Results.NotFound();
        });

        group.MapPost("/{username}/stop", async (string username, PresenceManager manager) =>
            await manager.StopAsync(username).ConfigureAwait(false) ? Results.Ok() : Results.NotFound());

        group.MapPost("/{username}/pause", (string username, PresenceManager manager) =>
            manager.SetManualPause(username, true) ? Results.Ok() : Results.NotFound());

        group.MapPost("/{username}/resume", (string username, PresenceManager manager) =>
            manager.SetManualPause(username, false) ? Results.Ok() : Results.NotFound());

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
        });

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
        });

        // Claims the free-to-play licenses of the announced games (or of the
        // ids passed in the body) on the live session.
        group.MapPost("/{username}/licenses", async (
            string username,
            FreeLicenseRequest? request,
            IAccountRepository repository,
            PresenceManager manager,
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

            // A giveaway spotted by the sweep carries its free package, which
            // lets the worker claim it on the store when the session refuses it.
            FreeLicenseResult result = await manager.RequestFreeLicensesAsync(
                username, appIds, FreeGamesEndpoints.FreePackages(freeGames.Current)).ConfigureAwait(false);

            return result.Ok
                ? Results.Ok(result)
                : Results.BadRequest(new { error = result.Message });
        });

        app.MapGet("/api/events", (int? limit, PresenceManager manager) =>
            Results.Ok(manager.GetRecentEvents(limit ?? 50)));
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Keeps only real Discord webhook URLs.</summary>
    private static string? ValidWebhook(string? url) =>
        NullIfEmpty(url) is { } trimmed && DiscordWebhook.IsValid(trimmed) ? trimmed : null;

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

    private static Dictionary<string, string>? SanitizeRichPresence(Dictionary<string, string>? pairs)
    {
        var cleaned = pairs?
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim());

        return cleaned is { Count: > 0 } ? cleaned : null;
    }
}
