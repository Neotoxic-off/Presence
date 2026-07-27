using System.Text.Json;
using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

public static class AccountEndpoints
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
                    List<AccountDto> accounts = repository.GetAll()
                        .Select(account => AccountDto.From(account, manager.GetSnapshot(account)))
                        .ToList();

                    string json = JsonSerializer.Serialize(accounts, StreamJsonOptions);

                    if (json != previous || ticksSinceWrite >= 15)
                    {
                        previous = json;
                        ticksSinceWrite = 0;
                        await context.Response.WriteAsync($"data: {json}\n\n", context.RequestAborted);
                        await context.Response.Body.FlushAsync(context.RequestAborted);
                    }
                    else
                    {
                        ticksSinceWrite++;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(1), context.RequestAborted);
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

            if (repository.Get(username) is not null)
            {
                return Results.Conflict(new { error = $"account '{username}' already exists" });
            }

            // Accounts are created bare (credentials only); games are picked
            // afterwards from the catalog. AppId 0 = not configured yet.
            uint appId = request.AppId is > 0 ? request.AppId.Value : 0;

            AccountRecord account = new()
            {
                Username = username,
                Password = NullIfEmpty(request.Password),
                GuardCode = NullIfEmpty(request.GuardCode),
                AppId = appId,
                ExtraAppIds = SanitizeExtraAppIds(request.ExtraAppIds, appId),
                GameName = NullIfEmpty(request.GameName),
                AutoStart = request.AutoStart ?? true,
                HumanizeHoursPerDay = Math.Clamp(request.HumanizeHours ?? 0, 0, 20),
                Profile = ParseProfile(request.Profile) ?? BehaviorProfile.Custom,
                RichPresence = SanitizeRichPresence(request.RichPresence),
                SharedSecret = NullIfEmpty(request.SharedSecret),
                GoalHours = Math.Clamp(request.GoalHours ?? 0, 0, 100000),
            };

            repository.Upsert(account);

            return Results.Created(
                $"/api/accounts/{Uri.EscapeDataString(username)}",
                AccountDto.From(account, manager.GetSnapshot(account)));
        });

        group.MapPut("/{username}", (
            string username,
            UpdateAccountRequest request,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            AccountRecord? existing = repository.Get(username);

            if (existing is null)
            {
                return Results.NotFound();
            }

            uint newAppId = request.AppId is > 0 ? request.AppId.Value : existing.AppId;

            // Keep the stored game name only while it still matches the app id;
            // a raw numeric app id change without a name clears it.
            string? newGameName = NullIfEmpty(request.GameName)
                ?? (newAppId == existing.AppId ? existing.GameName : null);

            AccountRecord updated = existing with
            {
                Password = NullIfEmpty(request.Password) ?? existing.Password,
                GuardCode = request.GuardCode is null ? existing.GuardCode : NullIfEmpty(request.GuardCode),
                AppId = newAppId,
                ExtraAppIds = request.ExtraAppIds is null
                    ? existing.ExtraAppIds.Where(id => id != newAppId).ToArray()
                    : SanitizeExtraAppIds(request.ExtraAppIds, newAppId),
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
                GoalHours = request.GoalHours is { } goal
                    ? Math.Clamp(goal, 0, 100000)
                    : existing.GoalHours,
            };

            repository.Upsert(updated);

            return Results.Ok(AccountDto.From(updated, manager.GetSnapshot(updated)));
        });

        group.MapDelete("/{username}", async (
            string username,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            if (repository.Get(username) is null)
            {
                return Results.NotFound();
            }

            await manager.DeleteAsync(username);
            repository.Delete(username);
            return Results.NoContent();
        });

        group.MapPost("/{username}/start", (
            string username,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            AccountRecord? account = repository.Get(username);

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
            await manager.StopAsync(username) ? Results.Ok() : Results.NotFound());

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
            AccountRecord? account = repository.Get(username);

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
            AccountRecord? account = repository.Get(username);

            if (account is null)
            {
                return Results.NotFound();
            }

            AccountRecord updated = account with { PinnedAchievement = NullIfEmpty(request.ApiName) };
            repository.Upsert(updated);

            return Results.Ok(AccountDto.From(updated, manager.GetSnapshot(updated)));
        });

        app.MapGet("/api/events", (int? limit, PresenceManager manager) =>
            Results.Ok(manager.GetRecentEvents(limit ?? 50)));
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static uint[] SanitizeExtraAppIds(uint[]? appIds, uint primaryAppId) =>
        (appIds ?? [])
            .Where(id => id > 0 && id != primaryAppId)
            .Distinct()
            .Take(30)
            .ToArray();

    private static BehaviorProfile? ParseProfile(string? profile) =>
        Enum.TryParse(profile, ignoreCase: true, out BehaviorProfile parsed) ? parsed : null;

    private static Dictionary<string, string>? SanitizeRichPresence(Dictionary<string, string>? pairs)
    {
        Dictionary<string, string>? cleaned = pairs?
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim());

        return cleaned is { Count: > 0 } ? cleaned : null;
    }
}
