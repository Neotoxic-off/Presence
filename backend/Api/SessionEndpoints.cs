using System.Security.Claims;
using Presence.Notifications;
using Presence.Security;

namespace Presence.Api;

/// <summary>
/// "Where you're signed in": each user lists and ends their own browser
/// sessions. Session-only: an API token is not a session and must not end one.
/// </summary>
internal static class SessionEndpoints
{
    public static void MapSessionEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/auth/sessions")
            .RequireSignedIn()
            .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);

        group.MapGet("/", (ClaimsPrincipal user, HttpRequest http, SessionStore sessions) =>
            Results.Ok(sessions.ListFor(AuthEndpoints.UserIdOf(user), TokenOf(http))));

        group.MapDelete("/{id}", (string id, ClaimsPrincipal user, SessionStore sessions, PushSubscriptionStore phones) =>
        {
            string userId = AuthEndpoints.UserIdOf(user);
            if (!sessions.RevokeById(userId, id))
            {
                return Results.NotFound();
            }

            phones.RemoveSession(userId, id);
            return Results.NoContent();
        });

        group.MapPost("/revoke-others", (ClaimsPrincipal user, HttpRequest http, SessionStore sessions, PushSubscriptionStore phones) =>
        {
            string userId = AuthEndpoints.UserIdOf(user);
            sessions.RevokeOthersOf(userId, TokenOf(http));
            phones.KeepOnlySession(userId, SessionIdOf(http));
            return Results.NoContent();
        });
    }

    /// <summary>The id of the request's sign-in session; null for an API token, which has none.</summary>
    public static string? SessionIdOf(HttpRequest http) => TokenOf(http) is { Length: > 0 } token ? SessionStore.IdOfToken(token) : null;

    private static string TokenOf(HttpRequest http) => http.Headers[SessionAuthenticationHandler.SessionHeader].ToString();
}
