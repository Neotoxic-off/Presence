using Presence.Notifications;

namespace Presence.Api;

/// <summary>The in-app notifications behind the header bell.</summary>
internal static class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/notifications");

        group.MapGet("/", (NotificationFeed feed) => Results.Ok(feed.Page()));

        // Up to the newest item the client saw: one that arrived since stays unread.
        group.MapPost("/read", (MarkReadRequest request, NotificationFeed feed) =>
        {
            if (request.UpTo is not { } upTo || upTo < 0)
            {
                return Results.BadRequest(new { error = "upTo must be the id of the newest notification seen" });
            }

            feed.MarkReadUpTo(upTo);
            return Results.NoContent();
        });
    }
}

internal sealed record MarkReadRequest(long? UpTo);
