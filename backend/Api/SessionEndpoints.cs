using System.Security.Claims;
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

        group.MapDelete("/{id}", (string id, ClaimsPrincipal user, SessionStore sessions) =>
            sessions.RevokeById(AuthEndpoints.UserIdOf(user), id) ? Results.NoContent() : Results.NotFound());

        group.MapPost("/revoke-others", (ClaimsPrincipal user, HttpRequest http, SessionStore sessions) =>
        {
            sessions.RevokeOthersOf(AuthEndpoints.UserIdOf(user), TokenOf(http));
            return Results.NoContent();
        });
    }

    private static string TokenOf(HttpRequest http) => http.Headers[SessionAuthenticationHandler.SessionHeader].ToString();
}
