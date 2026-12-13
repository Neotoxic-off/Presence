using Presence.Accounts;
using Presence.Authentication;
using Presence.Steam;
using Presence.Steam.Insights;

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
            PerAccountStore<CredentialTimes> credentials) =>
            repository.Find(username) is { } account
                ? Results.Ok(AccountChecklist.Build(manager.GetSnapshot(account).Health, credentials.Get(account.Username)))
                : Results.NotFound());

        // Role: Operator. Sensitive: tokenExpiresAt (when the stored sign-in stops working); no Visitor access.
        group.MapGet("/links", (string username, IAccountRepository repository, LinkHistory history) =>
            repository.Find(username) is { } account
                ? Results.Ok(history.Get(account.Username))
                : Results.NotFound());

        // Role: Operator. Visitor-scoped only with personaName; privacy is sensitive.
        group.MapGet("/profile", ([AsParameters] LiveAccountRoute route) =>
            InsightsEndpoints.WithLiveAccountAsync(route, async account =>
                Results.Ok(new ProfileReport(
                    account.PersonaNameOf(account.SteamId),
                    await account.GetPrivacySettingsAsync().ConfigureAwait(false) is { privacy_settings: { } settings }
                        ? AccountProfile.PrivacyOf(settings)
                        : null))));

        // Role: Admin: it changes the account on Steam.
        group.MapPut("/profile/name", (
            [AsParameters] LiveAccountRoute route,
            PersonaNameRequest request,
            ProfileEdits edits) =>
            AccountProfile.ValidName(request.Name) is not { } name
                ? Task.FromResult(Results.BadRequest(new { error = AccountProfile.NameError }))
                : InsightsEndpoints.WithLiveAccountAsync(route, account => Task.FromResult(Rename(account, name, edits))));
    }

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
