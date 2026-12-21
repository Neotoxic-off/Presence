using System.Security.Claims;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Users;
using Serilog;

namespace Presence.Api;

/// <summary>A device as the user menu lists it: never its endpoint or keys.</summary>
internal sealed record PushSubscriptionDto(string Id, string Service, DateTimeOffset CreatedAt, PushPreset Preset)
{
    public static PushSubscriptionDto From(PushSubscription subscription) =>
        new(subscription.Id, new Uri(subscription.Endpoint).Host, subscription.CreatedAt, subscription.Preset);
}

/// <summary>The shape of the browser's <c>PushSubscription.toJSON()</c>.</summary>
internal sealed record NewPushSubscriptionRequest(string? Endpoint, PushKeysRequest? Keys);

internal sealed record PushKeysRequest(string? P256dh, string? Auth);

internal sealed record PushPresetRequest(PushPreset? Preset);

internal sealed record PushRebindRequest(string? Endpoint);

internal sealed record PushTestRequest(string? Id);

/// <summary>Phone notifications: every role may turn them on, for their own devices only.</summary>
internal static class PushEndpoints
{
    public static IServiceCollection AddPushServices(this IServiceCollection services, PresenceOptions options)
    {
        services.AddSingleton(serviceProvider => new VapidKeys(
            options.PushKeysPath, serviceProvider.GetRequiredService<SecretCipher>(), Log.ForContext<VapidKeys>()));
        services.AddSingleton(serviceProvider => new PushSubscriptionStore(
            options.PushSubscriptionsPath,
            serviceProvider.GetRequiredService<SecretCipher>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<PushSubscriptionStore>()));
        services.AddSingleton(serviceProvider => new PushNotifier(
            serviceProvider.GetRequiredService<PushSubscriptionStore>(),
            serviceProvider.GetRequiredService<VapidKeys>(),
            serviceProvider.GetRequiredService<UserStore>(),
            serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(DiscordNotifier.HttpClientName),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<PushNotifier>()));
        return services;
    }

    public static void MapPushEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/push").RequireRole(Role.Visitor);

        group.MapGet("/key", (VapidKeys keys) => Results.Ok(new { publicKey = keys.PublicKey }));

        group.MapGet("/subscriptions", (PushSubscriptionStore store, ClaimsPrincipal user) =>
            Results.Ok(store.Of(AuthEndpoints.UserIdOf(user)).Select(PushSubscriptionDto.From)));

        group.MapPost("/subscriptions", (NewPushSubscriptionRequest request, HttpRequest http, PushSubscriptionStore store, ClaimsPrincipal user) =>
        {
            if (request is not { Endpoint: { } endpoint, Keys: { P256dh: { } p256dh, Auth: { } auth } })
            {
                return Error("endpoint, keys.p256dh and keys.auth are required");
            }

            if (PushSubscriptionRules.Problem(endpoint, p256dh, auth) is { } problem)
            {
                return Error(problem);
            }

            return store.Add(AuthEndpoints.UserIdOf(user), endpoint, p256dh, auth, SessionEndpoints.SessionIdOf(http)) switch
            {
                (PushChange.Done, { } added) => Results.Ok(PushSubscriptionDto.From(added)),
                (PushChange.TooMany, _) => Results.Conflict(
                    new { error = $"at most {PushSubscriptionStore.MaxPerUser} devices per user: remove one first" }),
                _ => NotSaved(),
            };
        });

        // Sent on every app load: ties this browser's device to the session it now runs in.
        group.MapPost("/rebind", (PushRebindRequest request, HttpRequest http, PushSubscriptionStore store, ClaimsPrincipal user) =>
            request.Endpoint is not { Length: > 0 and <= PushSubscriptionRules.MaxEndpointLength } endpoint
                ? Error("endpoint is required")
                : store.Rebind(AuthEndpoints.UserIdOf(user), endpoint, SessionEndpoints.SessionIdOf(http)) switch
                {
                    PushChange.Done => Results.NoContent(),
                    PushChange.NotFound => Results.NotFound(),
                    _ => NotSaved(),
                });

        group.MapPut("/subscriptions/{id}", (string id, PushPresetRequest request, PushSubscriptionStore store, ClaimsPrincipal user) =>
            request.Preset is not { } preset
                ? Error("preset must be important, everything or off")
                : store.SetPreset(AuthEndpoints.UserIdOf(user), id, preset) switch
                {
                    (PushChange.Done, { } updated) => Results.Ok(PushSubscriptionDto.From(updated)),
                    (PushChange.NotFound, _) => Results.NotFound(),
                    _ => NotSaved(),
                });

        group.MapDelete("/subscriptions/{id}", (string id, PushSubscriptionStore store, ClaimsPrincipal user) =>
            store.Remove(AuthEndpoints.UserIdOf(user), id) switch
            {
                PushChange.Done => Results.NoContent(),
                PushChange.NotFound => Results.NotFound(),
                _ => NotSaved(),
            });

        group.MapPost("/test", async (PushTestRequest request, PushSubscriptionStore store, PushNotifier push, ClaimsPrincipal user) =>
        {
            if (store.Of(AuthEndpoints.UserIdOf(user)).FirstOrDefault(subscription => subscription.Id == request.Id) is not { } subscription)
            {
                return Results.NotFound();
            }

            return await push.SendTestAsync(subscription).ConfigureAwait(false) switch
            {
                PushDelivery.Sent => Results.NoContent(),
                PushDelivery.Gone => Results.NotFound(
                    new { error = "this device is no longer subscribed: turn notifications on again" }),
                _ => Results.Json(
                    new { error = "the push service did not take the test: try again later" },
                    statusCode: StatusCodes.Status502BadGateway),
            };
        });
    }

    private static IResult Error(string message) => Results.BadRequest(new { error = message });

    private static IResult NotSaved() => Results.Json(
        new { error = "could not save the phone subscriptions: check the data folder" },
        statusCode: StatusCodes.Status500InternalServerError);
}
