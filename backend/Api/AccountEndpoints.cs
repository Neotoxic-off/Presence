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

            AccountRecord account = new()
            {
                Username = username,
                Password = NullIfEmpty(request.Password),
                GuardCode = NullIfEmpty(request.GuardCode),
                AppId = request.AppId is > 0 ? request.AppId.Value : AccountRecord.DefaultAppId,
                GameName = NullIfEmpty(request.GameName),
                AutoStart = request.AutoStart ?? true,
                HumanizeHoursPerDay = Math.Clamp(request.HumanizeHours ?? 0, 0, 20),
                WeeklySchedule = ValidSchedule(request.WeeklySchedule),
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
                GameName = newGameName,
                AutoStart = request.AutoStart ?? existing.AutoStart,
                HumanizeHoursPerDay = request.HumanizeHours is { } humanize
                    ? Math.Clamp(humanize, 0, 20)
                    : existing.HumanizeHoursPerDay,
                WeeklySchedule = request.WeeklySchedule is null
                    ? existing.WeeklySchedule
                    : ValidSchedule(request.WeeklySchedule),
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

        group.MapPost("/{username}/start", (string username, PresenceManager manager) =>
            manager.Start(username) ? Results.Ok() : Results.NotFound());

        group.MapPost("/{username}/stop", async (string username, PresenceManager manager) =>
            await manager.StopAsync(username) ? Results.Ok() : Results.NotFound());

        group.MapPost("/{username}/pause", (string username, PresenceManager manager) =>
            manager.SetManualPause(username, true) ? Results.Ok() : Results.NotFound());

        group.MapPost("/{username}/resume", (string username, PresenceManager manager) =>
            manager.SetManualPause(username, false) ? Results.Ok() : Results.NotFound());

        app.MapGet("/api/events", (int? limit, PresenceManager manager) =>
            Results.Ok(manager.GetRecentEvents(limit ?? 50)));
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>168 chars of 0/1; all-1 (or invalid) collapses to null = always on.</summary>
    private static string? ValidSchedule(string? schedule)
    {
        if (schedule is null
            || schedule.Length != 168
            || schedule.Any(character => character is not '0' and not '1')
            || !schedule.Contains('0'))
        {
            return null;
        }

        return schedule;
    }
}
