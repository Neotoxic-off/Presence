using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using Presence.Notifications;
using Presence.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Presence.Tests;

/// <summary>A clock that only moves when a test sets it.</summary>
public sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public ManualClock()
        : this(Start)
    {
    }

    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>
/// Stands in for the outside HTTP world (Steam, Discord): answers every
/// request with <see cref="Respond"/> and records what was sent.
/// </summary>
public sealed class StubHttp : IHttpClientFactory
{
    public StubHttp(Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        Respond = respond ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; }

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Bytes(byte[] body, string mediaType) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new(mediaType) } },
        };

    public HttpMessageHandler CreateHandler() => new Handler(this);

    public HttpClient CreateClient(string name) => new(CreateHandler());

    private sealed class Handler(StubHttp owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            owner.Requests.Enqueue(new RecordedRequest(
                request.Method,
                request.RequestUri,
                body,
                request.Headers.ToDictionary(header => header.Key, header => string.Join(',', header.Value), StringComparer.OrdinalIgnoreCase)));
            return owner.Respond(request);
        }
    }
}

public sealed record RecordedRequest(HttpMethod Method, Uri? Uri, string? Body, IReadOnlyDictionary<string, string> Headers);

internal static class WebhookStoreExtensions
{
    /// <summary>Adds a Discord integration, the kind every stored webhook had before integrations.</summary>
    public static (WebhookChange Change, Webhook? Webhook) AddDiscord(this WebhookStore store, string name, string url) =>
        store.Add(WebhookKind.Discord, name, new WebhookSettings(Url: url));
}

/// <summary>A logger that keeps what it writes; <see cref="FirstError"/> completes on the first error.</summary>
internal sealed class LogCapture : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public LogCapture()
    {
        Logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(this).CreateLogger();
    }

    public ILogger Logger { get; }

    public TaskCompletionSource<LogEvent> FirstError { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<string> Messages(LogEventLevel level) =>
        _events
            .Where(logEvent => logEvent.Level == level)
            .Select(logEvent => logEvent.RenderMessage(CultureInfo.InvariantCulture))
            .ToList();

    /// <summary>Every message written, each followed by its exception, if any, in full.</summary>
    public string AllText() => string.Join(
        '\n',
        _events.Select(logEvent => $"{logEvent.RenderMessage(CultureInfo.InvariantCulture)} {logEvent.Exception}"));

    public void Emit(LogEvent logEvent)
    {
        _events.Enqueue(logEvent);

        if (logEvent.Level >= LogEventLevel.Error)
        {
            FirstError.TrySetResult(logEvent);
        }
    }
}

/// <summary>A real notifier whose webhook list and in-app feed live in a test folder.</summary>
internal static class TestNotifier
{
    /// <summary>Posts through <paramref name="http"/> to each of <paramref name="webhookUrls"/>.</summary>
    public static DiscordNotifier Create(
        string directory, IHttpClientFactory http, TimeProvider clock, params string[] webhookUrls)
    {
        WebhookStore webhooks = new(
            Path.Combine(directory, "webhooks.json"), new SecretCipher("test-key", Logger.None), clock, Logger.None);

        foreach (string url in webhookUrls)
        {
            _ = webhooks.AddDiscord("test", url);
        }

        return new DiscordNotifier(
            webhooks,
            new NotificationFeed(Path.Combine(directory, "notifications.json"), clock, Logger.None),
            http.CreateClient(string.Empty),
            clock,
            Logger.None);
    }

    /// <summary>No webhook: notifications only reach the in-app feed.</summary>
    public static DiscordNotifier Silent(string directory) => Create(directory, new StubHttp(), TimeProvider.System);
}
