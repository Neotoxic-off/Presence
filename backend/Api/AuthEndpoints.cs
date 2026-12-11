using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Presence.Security;

namespace Presence.Api;

internal static class AuthEndpoints
{
    public const string AdminKeyHeader = "X-Admin-Key";
    public const string SessionHeader = "X-Session-Token";

    /// <summary>
    /// Set only by the frontend's login route: the backend listens on loopback, and
    /// the frontend builds its outgoing headers from scratch, so a browser cannot.
    /// </summary>
    public const string ClientAddressHeader = "X-Presence-Client-Ip";

    public const int MinimumKeyLength = 16;
    public const int MaxFailedLoginsPerClient = 5;
    public const int MaxFailedLoginsOverall = 50;

    // Must match the ADMIN_KEY value in .env.example: a key published on GitHub is no key.
    public const string ExamplePlaceholderKey = "change-me-to-a-long-random-key";

    private const string LoginPath = "/api/auth/login";
    private const string AllClients = "*";
    private const string UnknownClient = "unknown";

    public static bool IsUsableKey([NotNullWhen(true)] string? adminKey) =>
        !string.IsNullOrWhiteSpace(adminKey)
        && adminKey.Length >= MinimumKeyLength
        && adminKey != ExamplePlaceholderKey;

    /// <summary>Failed logins per client, under one overall ceiling, each per window.</summary>
    public static PartitionedRateLimiter<string> CreateFailedLoginLimiter(int perClient, int overall, TimeSpan window) =>
        PartitionedRateLimiter.CreateChained(
            PartitionedRateLimiter.Create<string, string>(
                client => RateLimitPartition.GetFixedWindowLimiter(client, _ => WindowOf(perClient, window))),
            PartitionedRateLimiter.Create<string, string>(
                _ => RateLimitPartition.GetFixedWindowLimiter(AllClients, _ => WindowOf(overall, window))));

    /// <summary>Requires a live session token on every /api request but the login.</summary>
    public static void UseSessionAuth(this WebApplication app, SessionStore sessions) =>
        app.Use(async (context, next) =>
        {
            PathString path = context.Request.Path;
            bool open = !path.StartsWithSegments("/api")
                || path.Equals(new PathString(LoginPath), StringComparison.OrdinalIgnoreCase);

            if (open || HasLiveSession(context.Request, sessions))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "sign in first" }).ConfigureAwait(false);
        });

    public static void MapAuthEndpoints(
        this WebApplication app, string adminKey, PartitionedRateLimiter<string> failedLogins, SessionStore sessions)
    {
        // Hashes have a fixed length, so the comparison leaks neither content nor key length.
        byte[] expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(adminKey));

        app.MapPost(LoginPath, (HttpRequest request) => Login(request, expectedHash, failedLogins, sessions));

        // Reached only with a live session (UseSessionAuth), so the header is set.
        app.MapPost("/api/auth/logout", (HttpRequest request) =>
        {
            sessions.Revoke(request.Headers[SessionHeader].ToString());
            return Results.NoContent();
        });
    }

    private static IResult Login(
        HttpRequest request, byte[] expectedHash, PartitionedRateLimiter<string> failedLogins, SessionStore sessions)
    {
        string client = ClientOf(request);

        // Checked before comparing: otherwise a locked-out client could still tell a right guess from a wrong one.
        using (RateLimitLease budgetLeft = failedLogins.AttemptAcquire(client, 0))
        {
            if (!budgetLeft.IsAcquired)
            {
                return Results.Json(
                    new { error = "too many failed sign-in attempts, retry in a minute" },
                    statusCode: StatusCodes.Status429TooManyRequests);
            }
        }

        byte[] providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(request.Headers[AdminKeyHeader].ToString()));
        if (!CryptographicOperations.FixedTimeEquals(providedHash, expectedHash))
        {
            failedLogins.AttemptAcquire(client).Dispose();
            return Results.Json(new { error = "invalid admin key" }, statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.Ok(new { token = sessions.Create() });
    }

    private static bool HasLiveSession(HttpRequest request, SessionStore sessions) =>
        request.Headers[SessionHeader].FirstOrDefault() is { Length: > 0 } token && sessions.IsValid(token);

    private static string ClientOf(HttpRequest request) =>
        IPAddress.TryParse(request.Headers[ClientAddressHeader].FirstOrDefault(), out IPAddress? address)
            ? address.ToString()
            : UnknownClient;

    private static FixedWindowRateLimiterOptions WindowOf(int permits, TimeSpan window) => new()
    {
        PermitLimit = permits,
        Window = window,
        QueueLimit = 0,
    };
}
