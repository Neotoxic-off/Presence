using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Presence.Api;
using Presence.Security;
using Presence.Steam;
using Presence.Users;
using Serilog;

namespace Presence.Notifications;

internal enum PushDelivery
{
    Sent,

    /// <summary>The push service no longer knows the device: the subscription is dropped.</summary>
    Gone,
    Failed,
}

/// <summary>What the service worker shows: a title, a short line and the page a tap opens.</summary>
internal sealed record PushPayload(string Title, string Body, string Url);

/// <summary>
/// The phone copy of the notifications, on top of the integrations: each
/// subscription gets what its user may see now (role, accounts, visitor
/// redaction) and what its preset asks for, as one message per batch.
/// Posts go through the integrations' client: no redirects, no URL logging.
/// </summary>
internal sealed class PushNotifier(
    PushSubscriptionStore subscriptions,
    VapidKeys keys,
    UserStore users,
    HttpClient http,
    TimeProvider clock,
    ILogger logger)
{
    public const string TestTitle = "Test notification";

    /// <summary>A day: older news is stale on a lock screen.</summary>
    private const string TimeToLiveSeconds = "86400";

    private const string AppName = "Presence";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Sends <paramref name="drafts"/> to every subscription that should get them. Never throws on a failed post.</summary>
    public Task SendAsync(IReadOnlyList<NotificationDraft> drafts) =>
        Task.WhenAll(subscriptions.GetAll().Select(subscription => SendToAsync(subscription, drafts)));

    public Task<PushDelivery> SendTestAsync(PushSubscription subscription) =>
        DeliverAsync(subscription, new PushPayload(TestTitle, "Phone notifications from Presence work.", "/"));

    /// <summary>
    /// "important": the error and warning levels (disconnected, re-link needed,
    /// backing off, failed claims, login expiring, Steam items waiting for an
    /// action) and reached goals; "everything": all of them; "off": none.
    /// </summary>
    public static bool Wants(PushPreset preset, NotificationDraft draft) => preset switch
    {
        PushPreset.Everything => true,
        PushPreset.Important => draft.Level is NotificationFeed.Error or NotificationFeed.Warning
            || draft.Title.StartsWith(PlaytimeGoals.ReachedTitle, StringComparison.Ordinal),
        _ => false,
    };

    private Task SendToAsync(PushSubscription subscription, IReadOnlyList<NotificationDraft> drafts)
    {
        // The user as they are now: a role or account change since subscribing applies at once.
        if (users.FindById(subscription.UserId) is not { } user)
        {
            subscriptions.Drop(subscription.Id);
            return Task.CompletedTask;
        }

        var scope = AccountScope.Of(user);
        List<NotificationDraft> wanted = [.. drafts.Where(draft => Wants(subscription.Preset, draft)
            && NotificationEndpoints.IsVisible(scope, draft.Username, draft.Title, draft.Detail))];

        return wanted.Count == 0 ? Task.CompletedTask : DeliverAsync(subscription, PayloadOf(wanted));
    }

    /// <summary>Title and account only: a lock screen shows it to anyone nearby.</summary>
    private static PushPayload PayloadOf(List<NotificationDraft> wanted)
    {
        NotificationDraft first = wanted[0];
        string account = first.Username ?? AppName;
        string body = wanted.Count == 1 ? account : $"{account} · +{wanted.Count - 1} more";
        string url = first.Username is null ? "/" : NotificationSections.AccountUrl(first.Username, first.Title);

        return new PushPayload(first.Title, body, url);
    }

    private async Task<PushDelivery> DeliverAsync(PushSubscription subscription, PushPayload payload)
    {
        // Checked again before each post: only an allowed push service is ever reached.
        if (PushSubscriptionRules.EndpointOf(subscription.Endpoint) is not { } endpoint
            || WebPush.Decode(subscription.P256dh) is not { } publicKey
            || WebPush.Decode(subscription.Auth) is not { } authSecret)
        {
            subscriptions.Drop(subscription.Id);
            return PushDelivery.Gone;
        }

        ByteArrayContent content = new(WebPush.Encrypt(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions), publicKey, authSecret));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Headers.ContentEncoding.Add("aes128gcm");

        using HttpRequestMessage request = new(HttpMethod.Post, endpoint) { Content = content };
        request.Headers.Add("TTL", TimeToLiveSeconds);
        request.Headers.TryAddWithoutValidation("Authorization", keys.Authorization(endpoint, clock.GetUtcNow()));

        return await PostAsync(subscription, request, endpoint.Host).ConfigureAwait(false);
    }

    /// <summary>Logs the push service's host only: the endpoint path is the device's credential.</summary>
    private async Task<PushDelivery> PostAsync(PushSubscription subscription, HttpRequestMessage request, string host)
    {
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return PushDelivery.Sent;
            }

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                subscriptions.Drop(subscription.Id);
                return PushDelivery.Gone;
            }

            logger.Debug("Push service {Host} answered {Status}", host, (int)response.StatusCode);
            return PushDelivery.Failed;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.Debug(exception, "Push service {Host} could not be reached", host);
            return PushDelivery.Failed;
        }
    }
}
