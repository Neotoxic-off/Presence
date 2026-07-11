using Presence.Accounts;
using Presence.Steam;

namespace Presence.Api;

public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts");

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

            AccountRecord updated = existing with
            {
                Password = NullIfEmpty(request.Password) ?? existing.Password,
                GuardCode = request.GuardCode is null ? existing.GuardCode : NullIfEmpty(request.GuardCode),
                AppId = request.AppId is > 0 ? request.AppId.Value : existing.AppId,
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
