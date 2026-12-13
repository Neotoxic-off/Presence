using System.Security.Claims;
using Presence.Notifications;
using Presence.Security;
using Presence.Users;

namespace Presence.Api;

/// <summary>
/// The in-app notifications behind the header bell. Each user has their own
/// read marker; a visitor sees only their accounts' items, minus sensitive ones.
/// </summary>
internal static class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/notifications").RequireRole(Role.Visitor);

        group.MapGet("/", (NotificationFeed feed, ClaimsPrincipal user) =>
            Results.Ok(feed.Page(AuthEndpoints.UserIdOf(user), VisibleTo(AccountScope.Of(user)))));

        // Up to the newest item the client saw: one that arrived since stays unread.
        group.MapPost("/read", (MarkReadRequest request, NotificationFeed feed, ClaimsPrincipal user) =>
        {
            if (request.UpTo is not { } upTo || upTo < 0)
            {
                return Results.BadRequest(new { error = "upTo must be the id of the newest notification seen" });
            }

            feed.MarkReadUpTo(upTo, AuthEndpoints.UserIdOf(user));
            return Results.NoContent();
        });
    }

    /// <summary>The one visibility rule of the bell and the phone notifications.</summary>
    public static bool IsVisible(AccountScope scope, string? username, string title, string detail) =>
        !scope.IsLimited || (scope.Includes(username) && !VisitorRedaction.IsSensitive($"{title} {detail}"));

    private static Func<AppNotification, bool> VisibleTo(AccountScope scope) =>
        item => IsVisible(scope, item.Username, item.Title, item.Detail);
}

internal sealed record MarkReadRequest(long? UpTo);
