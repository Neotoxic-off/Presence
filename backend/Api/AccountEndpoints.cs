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
                    List<AccountDto> accounts = repository.GetAll().Select(account =>
                    {
                        (WorkerStatus status, string? lastError) = manager.GetStatus(account.Username);
                        return AccountDto.From(account, status, lastError);
                    }).ToList();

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
            IEnumerable<AccountDto> accounts = repository.GetAll().Select(account =>
            {
                (WorkerStatus status, string? lastError) = manager.GetStatus(account.Username);
                return AccountDto.From(account, status, lastError);
            });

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
            };

            repository.Upsert(account);

            (WorkerStatus status, string? lastError) = manager.GetStatus(username);
            return Results.Created($"/api/accounts/{Uri.EscapeDataString(username)}", AccountDto.From(account, status, lastError));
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
            };

            repository.Upsert(updated);

            (WorkerStatus status, string? lastError) = manager.GetStatus(username);
            return Results.Ok(AccountDto.From(updated, status, lastError));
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
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
