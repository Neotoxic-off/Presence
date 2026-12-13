using System.Security.Claims;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Security;
using Presence.Steam.Insights;
using Presence.Steam;
using Presence.Users;

namespace Presence.Api;

internal sealed record PersonaNameRequest(string? Name);

/// <summary>
/// Checking and managing one account: its checklist, its QR link history and
/// its Steam profile. The checklist and the history need no live session; the
/// profile does (a stopped account answers 409).
/// </summary>
internal static class AccountToolsEndpoints
{
    public static void MapAccountToolsEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts/{username}");

        // Role: Operator. Visitor-scoped only without credentialChanges and the email, Steam Guard and phone details (they map the account's weak spots).
        group.MapGet("/checklist", (
            string username,
            IAccountRepository repository,
            PresenceManager manager,
            PerAccountStore<CredentialTimes> credentials,
            ClaimsPrincipal user) =>
            repository.Find(username) is { } account
                ? Results.Ok(ForScope(
                    AccountChecklist.Build(manager.GetSnapshot(account).Health, credentials.Get(account.Username)),
                    AccountScope.Of(user)))
                : Results.NotFound())
            .RequireRole(Role.Visitor);

        // Role: Operator. Sensitive: tokenExpiresAt (when the stored sign-in stops working); no Visitor access.
        group.MapGet("/links", (string username, IAccountRepository repository, LinkHistory history) =>
            repository.Find(username) is { } account
                ? Results.Ok(history.Get(account.Username))
                : Results.NotFound())
            .RequireRole(Role.Operator);

        // Role: Operator. Visitor-scoped only with personaName; privacy is sensitive.
        group.MapGet("/profile", ([AsParameters] LiveAccountRoute route, ClaimsPrincipal user) =>
            InsightsEndpoints.WithLiveAccountAsync(route, async account =>
                Results.Ok(new ProfileReport(
                    account.PersonaNameOf(account.SteamId),
                    !AccountScope.Of(user).IsLimited
                    && await account.GetPrivacySettingsAsync().ConfigureAwait(false) is { privacy_settings: { } settings }
                        ? AccountProfile.PrivacyOf(settings)
                        : null))))
            .RequireRole(Role.Visitor);

        // Role: Admin: it changes the account on Steam.
        group.MapPut("/profile/name", (
            [AsParameters] LiveAccountRoute route,
            PersonaNameRequest request,
            ProfileEdits edits) =>
            AccountProfile.ValidName(request.Name) is not { } name
                ? Task.FromResult(Results.BadRequest(new { error = AccountProfile.NameError }))
                : InsightsEndpoints.WithLiveAccountAsync(route, account => Task.FromResult(Rename(account, name, edits))))
            .RequireRole(Role.Admin);
    }

    /// <summary>Checks that map the account's weak spots, left out of a visitor's checklist.</summary>
    private static readonly HashSet<string> VisitorHiddenChecks = ["email", "steam-guard", "phone"];

    /// <summary>A visitor gets the checklist without the email, Steam Guard and phone checks nor the sign-in detail changes.</summary>
    private static ChecklistReport ForScope(ChecklistReport report, AccountScope scope) =>
        scope.IsLimited
            ? report with { Items = [.. report.Items.Where(item => !VisitorHiddenChecks.Contains(item.Id))], CredentialChanges = [] }
            : report;

    private static IResult Rename(ILiveAccount account, string name, ProfileEdits edits)
    {
        if (!edits.TryAcquire(account.Username))
        {
            return Results.Json(
                new { error = $"at most {ProfileEdits.PermitsPerWindow} profile edits every {ProfileEdits.Window.TotalMinutes:0} minutes — try again later" },
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        account.SetPersonaName(name);
        account.AddEvent("info", $"Profile name change to “{name}” sent to Steam");
        return Results.Accepted(value: new { personaName = name });
    }
}
