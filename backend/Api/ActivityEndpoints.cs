using System.Globalization;
using Presence.Accounts;
using Presence.Security;
using Presence.Steam.Activity;
using Presence.Users;

namespace Presence.Api;

/// <summary>Raw pasted text: one or more keys separated by spaces, commas or new lines.</summary>
internal sealed record RedeemKeysRequest(string? Keys);

internal sealed record AccountPending(string Username, PendingCounts Pending);

/// <summary>
/// Key activation and the pending-items counts of the live accounts. A
/// stopped account answers 409, an unknown one 404, a malformed paste 400 and
/// an account cooling down after failed keys 429.
/// </summary>
internal static class ActivityEndpoints
{
    /// <summary>Counts older than this are read from Steam again.</summary>
    public static readonly TimeSpan PendingMaxAge = TimeSpan.FromMinutes(5);

    public static void MapActivityEndpoints(this WebApplication app)
    {
        // Role: Operator — every live account's counts, not scoped to a visitor's links.
        app.MapGet("/api/activity/pending", ListPendingAsync).RequireRole(Role.Operator);

        // Role: Admin — redeems keys on the account; the results are sensitive.
        app.MapPost("/api/accounts/{username}/keys", RedeemKeysAsync).RequireRole(Role.Admin);
    }

    private static async Task<IResult> ListPendingAsync(IAccountActivities accounts)
    {
        IAccountActivity[] live = [.. accounts.RunningUsernames.Select(accounts.FindActivity).OfType<IAccountActivity>()];
        PendingCounts?[] counts = await Task.WhenAll(live.Select(account => account.PendingAsync(PendingMaxAge))).ConfigureAwait(false);

        return Results.Ok(live
            .Select((account, index) => counts[index] is { } pending ? new AccountPending(account.Username, pending) : null)
            .OfType<AccountPending>());
    }

    private static async Task<IResult> RedeemKeysAsync(
        string username,
        RedeemKeysRequest request,
        IAccountRepository repository,
        IAccountActivities accounts,
        KeyRedeemer redeemer)
    {
        if (repository.Find(username) is not { } account)
        {
            return Results.NotFound();
        }

        KeyInput input = CdKeys.Read(request.Keys);

        if (input.Error is { } error)
        {
            return Results.BadRequest(new { error });
        }

        if (accounts.FindActivity(account.Username) is not { } activity)
        {
            return Results.Conflict(new { error = $"{account.Username} is not running" });
        }

        KeyRedeemReport report = await redeemer.RedeemAsync(activity, input.Keys).ConfigureAwait(false);

        return report.Status switch
        {
            KeyRedeemStatus.Busy => Results.Conflict(new { error = "keys are already being activated on this account" }),
            KeyRedeemStatus.CoolingDown => Results.Json(
                new
                {
                    error = $"too many failed keys: try again after {report.CooldownUntil?.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC",
                    report.CooldownUntil,
                },
                statusCode: StatusCodes.Status429TooManyRequests),
            _ => Results.Ok(report),
        };
    }
}
