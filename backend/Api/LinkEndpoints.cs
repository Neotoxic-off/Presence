using Presence.Authentication;
using Presence.Security;
using Presence.Users;

namespace Presence.Api;

/// <summary>Null adds a new account; a username re-links that stored account.</summary>
internal sealed record LinkRequest(string? Username);

/// <summary>
/// QR code linking, the only way an account joins or renews its refresh token:
/// start a link, poll it while the owner scans the code, or abandon it.
/// </summary>
internal static class LinkEndpoints
{
    public static void MapLinkEndpoints(this WebApplication app)
    {
        // Not under /api/accounts: an account named "link" would lose its own routes.
        RouteGroupBuilder group = app.MapGroup("/api/links")
            .RequireRole(Role.Admin)
            .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);

        // Role: Admin: adds an account, or with a username re-links it (same SteamID only).
        group.MapPost("/", async (LinkRequest? request, HttpContext http, QrLinkSessions links) =>
        {
            if (request?.Username is { } username)
            {
                AuditEndpoints.NameTarget(http, username);
            }

            LinkStartResult result = await links.StartAsync(request?.Username).ConfigureAwait(false);

            return result.Refusal switch
            {
                LinkRefusal.UnknownAccount => Results.NotFound(),
                LinkRefusal.TooManyPending => Results.Json(
                    new { error = $"{QrLinkSessions.MaxPending} QR links are already pending — finish or cancel one first" },
                    statusCode: StatusCodes.Status429TooManyRequests),
                LinkRefusal.SteamUnavailable => Results.Json(
                    new { error = result.Error },
                    statusCode: StatusCodes.Status502BadGateway),
                _ => Results.Ok(result.Link),
            };
        });

        group.MapGet("/{id}", (string id, QrLinkSessions links) =>
            links.Get(id) is { } link ? Results.Ok(link) : Results.NotFound());

        group.MapDelete("/{id}", (string id, QrLinkSessions links) =>
            links.Cancel(id) ? Results.NoContent() : Results.NotFound());
    }
}
