using System.Collections.Concurrent;
using System.Net;

namespace Presence.Tests;

/// <summary>
/// A clock whose timers fire at once, so a watcher's pauses cost no time.
/// Records every wait; <see cref="OnWait"/> lets a test stop a loop or move time.
/// </summary>
public sealed class InstantClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = ManualClock.Start;

    public ConcurrentQueue<TimeSpan> Waits { get; } = new();

    public Action<TimeSpan>? OnWait { get; set; }

    // Set by StopAt: from then on no timer fires, so a delay ends only through its cancellation
    // and a loop cannot run one more turn by winning the race against the cancel.
    private volatile bool _stopped;

    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Enqueue(dueTime);
        OnWait?.Invoke(dueTime);

        if (!_stopped)
        {
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return new FiredTimer();
    }

    /// <summary>Cancels <paramref name="stop"/> on the <paramref name="occurrence"/>-th wait of <paramref name="due"/>.</summary>
    public void StopAt(TimeSpan due, int occurrence, CancellationTokenSource stop, TimeSpan advanceEach = default)
    {
        int seen = 0;
        OnWait = wait =>
        {
            if (wait != due)
            {
                return;
            }

            Now += advanceEach;

            if (Interlocked.Increment(ref seen) == occurrence)
            {
                _stopped = true;
                stop.Cancel();
            }
        };
    }

    private sealed class FiredTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>Answers each request with the first route whose key is part of the URL, else 404.</summary>
internal static class Routes
{
    public static Func<HttpRequestMessage, HttpResponseMessage> By(
        params (string UrlPart, Func<HttpResponseMessage> Respond)[] routes) =>
        request =>
        {
            string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            (string UrlPart, Func<HttpResponseMessage> Respond) match =
                routes.FirstOrDefault(route => url.Contains(route.UrlPart, StringComparison.Ordinal));
            return match.Respond?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NotFound);
        };

    public static Func<HttpResponseMessage> Json(string body) => () => StubHttp.Json(body);

    public static Func<HttpResponseMessage> Status(HttpStatusCode status) => () => new HttpResponseMessage(status);

    public static Func<HttpResponseMessage> Jpeg(byte[] bytes) => () => StubHttp.Bytes(bytes, "image/jpeg");

    public static Func<HttpResponseMessage> Fail() => () => throw new HttpRequestException("connection refused");

    public static int Count(StubHttp http, string urlPart) =>
        http.Requests.Count(request => request.Uri?.AbsoluteUri.Contains(urlPart, StringComparison.Ordinal) == true);
}
