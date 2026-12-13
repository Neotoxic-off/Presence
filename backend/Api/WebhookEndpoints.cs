using Presence.Notifications;
using Presence.Security;
using Presence.Users;

namespace Presence.Api;

/// <summary>A webhook as the UI sees it: never its URL, only a hint to tell it apart.</summary>
internal sealed record WebhookDto(string Id, string Name, string Hint, DateTimeOffset CreatedAt)
{
    public static WebhookDto From(Webhook webhook) => new(webhook.Id, webhook.Name, webhook.Hint, webhook.CreatedAt);
}

internal sealed record NewWebhookRequest(string? Name, string? Url);

/// <summary>The Discord webhooks of the Settings page. The URL goes in once and never comes back out.</summary>
internal static class WebhookEndpoints
{
    public static void MapWebhookEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/settings/webhooks").RequireRole(Role.Admin);

        group.MapGet("/", (WebhookStore webhooks) => Results.Ok(webhooks.GetAll().Select(WebhookDto.From)));

        group.MapPost("/", (NewWebhookRequest request, WebhookStore webhooks) =>
        {
            string name = request.Name?.Trim() ?? string.Empty;
            string url = request.Url?.Trim() ?? string.Empty;

            if (WebhookStore.Problem(name, url) is { } problem)
            {
                return Results.BadRequest(new { error = problem });
            }

            return webhooks.Add(name, url) switch
            {
                (_, { } added) => Results.Created($"/api/settings/webhooks/{added.Id}", WebhookDto.From(added)),
                (WebhookChange.Full, _) => Results.Conflict(new { error = $"at most {WebhookStore.MaxCount} webhooks: delete one first" }),
                _ => NotSaved(),
            };
        });

        group.MapDelete("/{id}", (string id, WebhookStore webhooks) => webhooks.Remove(id) switch
        {
            WebhookChange.Done => Results.NoContent(),
            WebhookChange.NotFound => Results.NotFound(),
            _ => NotSaved(),
        });

        group.MapPost("/{id}/test", async (string id, WebhookStore webhooks, DiscordNotifier notifier) =>
        {
            if (webhooks.Find(id) is not { } webhook)
            {
                return Results.NotFound();
            }

            bool sent = webhooks.Decrypt(webhook) is { } target
                && await notifier.SendTestAsync(target).ConfigureAwait(false);

            return sent
                ? Results.NoContent()
                : Results.Json(
                    new { error = "Discord did not accept the test message: check that the webhook still exists" },
                    statusCode: StatusCodes.Status502BadGateway);
        });
    }

    private static IResult NotSaved() => Results.Json(
        new { error = "could not save the webhook list: check the data folder" },
        statusCode: StatusCodes.Status500InternalServerError);
}
