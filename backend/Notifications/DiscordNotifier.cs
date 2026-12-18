using System.Net;
using System.Text;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// The one way out for every notification: each one is kept in the in-app
/// feed and posted to every enabled integration, rendered for its service
/// from the one neutral model, <see cref="Embed"/>, and pushed to the phones.
/// </summary>
internal sealed class DiscordNotifier(
    WebhookStore webhooks,
    NotificationFeed feed,
    HttpClient http,
    TimeProvider clock,
    ILogger logger)
{
    public const uint Red = 0xED4245;
    public const uint Orange = 0xE67E22;
    public const uint Green = 0x57F287;
    public const uint Pink = 0xEB459E;
    public const uint Gray = 0x95A5A6;

    /// <summary>
    /// The HTTP client of the integration posts, registered without request
    /// logging and redirects: URLs hold tokens, and a post must not be sent on elsewhere.
    /// </summary>
    public const string HttpClientName = "webhooks";

    /// <summary>Longest in-app detail line; the full text stays on the integrations.</summary>
    public const int MaxDetailLength = 200;

    /// <summary>How often a heartbeat integration is pinged; set its monitor's period to match.</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(5);

    /// <summary>A post the service rate-limits is sent again at most this many times.</summary>
    public const int MaxRateLimitRetries = 3;

    /// <summary>A longer wait asked by a 429 is not waited out: the post fails instead of holding notifications back.</summary>
    public static readonly TimeSpan MaxRetryWait = TimeSpan.FromMinutes(1);

    /// <summary>
    /// One notification, in Discord's embed shape and markdown (<c>**bold**</c>,
    /// <c>[text](url)</c>, <c>&lt;t:unix:R&gt;</c>), which each integration
    /// renders in its own format. <paramref name="Username"/> is the account
    /// it is about: never sent out, it links the in-app notification.
    /// A blank title or description is left out. <paramref name="InlineFields"/>
    /// off gives each field its own row, for values longer than a number.
    /// </summary>
    internal sealed record Embed(
        string Title,
        string Description,
        uint Color,
        string? ImageUrl = null,
        string? ThumbnailUrl = null,
        IReadOnlyList<(string Name, string Value)>? Fields = null,
        string? AuthorName = null,
        string? AuthorAvatarUrl = null,
        string? AuthorUrl = null,
        string? Url = null,
        string? FooterText = null,
        string? Username = null,
        bool InlineFields = true);

    /// <summary>The phones, which get what the feed gets; null where phone notifications are not wired (tests).</summary>
    public PushNotifier? Push { get; init; }

    /// <summary>
    /// Records <paramref name="embeds"/> in the in-app feed now, then posts them
    /// in the background to every enabled integration.
    /// With <paramref name="feedSummary"/>, the feed (and the phones) keep only
    /// that embed: a roster or recap of every account would flood them.
    /// </summary>
    public void NotifyBatch(IReadOnlyList<Embed> embeds, Embed? feedSummary = null) =>
        _ = NotifyInBackground(embeds, feedSummary);

    /// <summary><see cref="NotifyBatch"/>, returning the background delivery so a test can wait for it to end.</summary>
    internal Task NotifyInBackground(IReadOnlyList<Embed> embeds, Embed? feedSummary = null)
    {
        NotificationDraft[] drafts = Record(feedSummary is null ? embeds : [feedSummary]);
        var delivery = Task.Run(() => PostToAllAsync(embeds, drafts));
        delivery.LogFailure(logger, "Notification delivery failed");
        return delivery;
    }

    /// <summary>
    /// Records <paramref name="embeds"/>, then posts them to every enabled
    /// integration at once. A failed post is logged and kept as the
    /// integration's status, never thrown, and does not hold back the others:
    /// a notification must not break its caller.
    /// </summary>
    public async Task SendAsync(IReadOnlyList<Embed> embeds)
    {
        NotificationDraft[] drafts = Record(embeds);
        await PostToAllAsync(embeds, drafts).ConfigureAwait(false);
    }

    /// <summary>
    /// Pings every enabled heartbeat now, then every <see cref="HeartbeatInterval"/>
    /// until <paramref name="cancellationToken"/> stops the app.
    /// </summary>
    public async Task RunHeartbeatsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await PingHeartbeatsAsync().ConfigureAwait(false);
                await Task.Delay(HeartbeatInterval, clock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>One ping to each enabled heartbeat, its outcome kept as the integration's status.</summary>
    public Task PingHeartbeatsAsync() =>
        Task.WhenAll(webhooks.Targets().Where(IsHeartbeat).Select(target => DeliverAsync(target, [])));

    /// <summary>Posts a short test message to <paramref name="target"/> only, enabled or not.</summary>
    public Task<DeliveryStatus> SendTestAsync(WebhookTarget target) =>
        DeliverAsync(target, [new Embed("Test notification", $"Presence notifications reach **{target.Name}**.", Green)]);

    private NotificationDraft[] Record(IReadOnlyList<Embed> embeds)
    {
        NotificationDraft[] drafts = [.. embeds.Select(ToDraft)];
        feed.Add(drafts);
        return drafts;
    }

    private async Task PostToAllAsync(IReadOnlyList<Embed> embeds, IReadOnlyList<NotificationDraft> drafts)
    {
        if (embeds.Count == 0)
        {
            return;
        }

        IEnumerable<Task> posts = webhooks.Targets()
            .Where(target => !IsHeartbeat(target))
            .Select(target => DeliverAsync(target, embeds));
        await Task.WhenAll(Push is null ? posts : posts.Append(Push.SendAsync(drafts))).ConfigureAwait(false);
    }

    /// <summary>Sends every post, even after one fails, and keeps the outcome as the integration's status.</summary>
    private async Task<DeliveryStatus> DeliverAsync(WebhookTarget target, IReadOnlyList<Embed> embeds)
    {
        string? failure = null;

        foreach (OutboundRequest request in WebhookServices.Of(target.Kind).Format(embeds, target.Settings, clock.GetUtcNow()))
        {
            failure = await PostAsync(target, request).ConfigureAwait(false) ?? failure;
        }

        DeliveryStatus status = new(failure is null, clock.GetUtcNow(), failure);
        webhooks.RecordDelivery(target.Id, status);
        return status;
    }

    /// <summary>
    /// The wait a 429 asks for in its Retry-After header (seconds or a date),
    /// or null when the response is not a 429, gives no wait, or asks more than
    /// <see cref="MaxRetryWait"/>.
    /// </summary>
    internal static TimeSpan? RetryAfterOf(HttpResponseMessage response, DateTimeOffset now)
    {
        if (response.StatusCode != HttpStatusCode.TooManyRequests || response.Headers.RetryAfter is not { } retryAfter)
        {
            return null;
        }

        TimeSpan? wait = retryAfter.Delta ?? retryAfter.Date - now;
        return wait > MaxRetryWait ? null : TimeSpan.FromTicks(Math.Max(0, wait?.Ticks ?? 0));
    }

    /// <summary>
    /// Null when accepted, else a short reason. A 429 (Discord allows 5 posts
    /// in 2 seconds per webhook) is sent again after the wait it asks for.
    /// </summary>
    private async Task<string?> PostAsync(WebhookTarget target, OutboundRequest outbound)
    {
        for (int attempt = 0; ; attempt++)
        {
            (string? failure, TimeSpan? retryAfter) = await PostOnceAsync(target, outbound).ConfigureAwait(false);

            if (retryAfter is not { } wait || attempt >= MaxRateLimitRetries)
            {
                return failure;
            }

            logger.Debug("{Kind} integration {Name} is rate limited, retrying in {Wait}", target.Kind, target.Name, wait);
            await Task.Delay(wait, clock).ConfigureAwait(false);
        }
    }

    /// <summary>Never logs the URL nor a header: they hold credentials.</summary>
    private async Task<(string? Failure, TimeSpan? RetryAfter)> PostOnceAsync(WebhookTarget target, OutboundRequest outbound)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, outbound.Url)
        {
            Content = new StringContent(outbound.Body, Encoding.UTF8, "application/json"),
        };

        foreach ((string name, string value) in outbound.Headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        try
        {
            using HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return (null, null);
            }

            logger.Debug("{Kind} integration {Name} answered {Status}", target.Kind, target.Name, (int)response.StatusCode);
            return ($"HTTP {(int)response.StatusCode}", RetryAfterOf(response, clock.GetUtcNow()));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.Debug(exception, "{Kind} integration {Name} failed", target.Kind, target.Name);
            return (exception is TaskCanceledException ? "timed out" : "network error", null);
        }
    }

    private static bool IsHeartbeat(WebhookTarget target) => target.Kind == WebhookKind.Heartbeat;

    private static NotificationDraft ToDraft(Embed embed) =>
        new(embed.Username, embed.Title, DetailOf(embed), MessageText.Level(embed.Color));

    /// <summary>The description, else the fields, as one short plain-text line.</summary>
    private static string DetailOf(Embed embed)
    {
        string text = embed.Description.Length > 0
            ? embed.Description
            : string.Join(" · ", (embed.Fields ?? []).Select(field => $"{field.Name}: {field.Value}"));

        return MessageText.Truncate(MessageText.Plain(text), MaxDetailLength);
    }
}
