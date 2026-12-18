using System.Text.Json.Serialization;
using Presence.Notifications;
using Presence.Security;
using Presence.Users;

namespace Presence.Api;

/// <summary>
/// An integration as the UI sees it: never a URL or token, only a hint to tell
/// it apart. <paramref name="SigningSecret"/> is set once, in the answer that
/// creates a signed generic webhook, so its receiver can check signatures.
/// </summary>
internal sealed record WebhookDto(
    string Id,
    WebhookKind Kind,
    string Name,
    string Hint,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DeliveryStatus? LastDelivery,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SigningSecret = null)
{
    public static WebhookDto From(Webhook webhook) => new(
        webhook.Id, webhook.Kind, webhook.Name, webhook.Hint, webhook.Enabled, webhook.CreatedAt, webhook.LastDelivery);
}

/// <summary>A new integration; <paramref name="Kind"/> defaults to Discord, as before integrations existed.</summary>
internal sealed record NewWebhookRequest(
    WebhookKind? Kind,
    string? Name,
    string? Url,
    string? Token,
    string? ChatId,
    string? Topic,
    string? UserKey,
    bool? Signed)
{
    public WebhookSettings Settings() => new(Clean(Url), Clean(Token), Clean(ChatId), Clean(Topic), Clean(UserKey));

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// A change to an integration: its name and enabled flag only. The settings
/// are bound only to refuse them: a new host with the stored token would let
/// the test message leak it.
/// </summary>
internal sealed record WebhookUpdateRequest(
    string? Name,
    bool? Enabled,
    string? Url,
    string? Token,
    string? ChatId,
    string? Topic,
    string? UserKey)
{
    public const string SettingsError = "settings cannot be changed: delete the integration and add it again";

    public bool ChangesSettings => new[] { Url, Token, ChatId, Topic, UserKey }.Any(value => value is not null);
}

/// <summary>
/// The integrations of the Settings page. Secrets go in and never come back
/// out; only the signing secret of a generic webhook is shown, once.
/// </summary>
internal static class WebhookEndpoints
{
    public static void MapWebhookEndpoints(this WebApplication app)
    {
        // A leaked token must not add a webhook that outlives it and carries chat text out.
        RouteGroupBuilder group = app.MapGroup("/api/settings/webhooks")
            .RequireRole(Role.Admin)
            .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);

        // Role: Admin. Lists the integrations, hints only.
        group.MapGet("/", (WebhookStore webhooks) => Results.Ok(webhooks.GetAll().Select(WebhookDto.From)));
        // Role: Admin. Adds an integration; its secrets go in once.
        group.MapPost("/", Create);
        // Role: Admin. Renames, enables or disables an integration.
        group.MapPut("/{id}", Update);

        // Role: Admin. Deletes an integration.
        group.MapDelete("/{id}", (string id, WebhookStore webhooks) => webhooks.Remove(id) switch
        {
            WebhookChange.Done => Results.NoContent(),
            WebhookChange.NotFound => Results.NotFound(),
            _ => NotSaved(),
        });

        // Role: Admin. Posts a test message to one integration.
        group.MapPost("/{id}/test", TestAsync);
    }

    private static IResult Create(NewWebhookRequest request, HttpContext http, WebhookStore webhooks)
    {
        WebhookKind kind = request.Kind ?? WebhookKind.Discord;
        string name = request.Name?.Trim() ?? string.Empty;
        WebhookSettings settings = request.Settings();

        if (kind == WebhookKind.Generic && request.Signed == true)
        {
            settings = settings with { SigningSecret = GenericWebhook.NewSigningSecret() };
        }

        if (WebhookStore.Problem(kind, name, settings) is { } problem)
        {
            return Results.BadRequest(new { error = problem });
        }

        AuditEndpoints.NameTarget(http, name);

        return webhooks.Add(kind, name, settings) switch
        {
            (_, { } added) => Results.Created(
                $"/api/settings/webhooks/{added.Id}",
                WebhookDto.From(added) with { SigningSecret = settings.SigningSecret }),
            (WebhookChange.Full, _) => Results.Conflict(new { error = $"at most {WebhookStore.MaxCount} integrations: delete one first" }),
            _ => NotSaved(),
        };
    }

    private static IResult Update(string id, WebhookUpdateRequest request, WebhookStore webhooks)
    {
        if (webhooks.Find(id) is not { } webhook)
        {
            return Results.NotFound();
        }

        string name = request.Name?.Trim() ?? webhook.Name;
        string? problem = request.ChangesSettings
            ? WebhookUpdateRequest.SettingsError
            : name.Length is < 1 or > WebhookStore.MaxNameLength ? WebhookStore.NameError : null;

        if (problem is not null)
        {
            return Results.BadRequest(new { error = problem });
        }

        return webhooks.Update(id, name, request.Enabled ?? webhook.Enabled) switch
        {
            (_, { } updated) => Results.Ok(WebhookDto.From(updated)),
            (WebhookChange.NotFound, _) => Results.NotFound(),
            _ => NotSaved(),
        };
    }

    private static async Task<IResult> TestAsync(string id, WebhookStore webhooks, DiscordNotifier notifier)
    {
        if (webhooks.Find(id) is not { } webhook)
        {
            return Results.NotFound();
        }

        string service = WebhookServices.Of(webhook.Kind).DisplayName;

        (WebhookTarget? target, string? unusable) = webhooks.Resolve(webhook);

        if (target is null)
        {
            return Results.Json(
                new { error = $"{webhook.Name} {unusable}: add it again" },
                statusCode: StatusCodes.Status502BadGateway);
        }

        DeliveryStatus status = await notifier.SendTestAsync(target).ConfigureAwait(false);

        return status.Ok
            ? Results.NoContent()
            : Results.Json(
                new { error = $"{service} did not accept the test message ({status.Error}): check the settings" },
                statusCode: StatusCodes.Status502BadGateway);
    }

    private static IResult NotSaved() => Results.Json(
        new { error = "could not save the integration list: check the data folder" },
        statusCode: StatusCodes.Status500InternalServerError);
}
