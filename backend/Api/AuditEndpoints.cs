using System.Net;
using System.Security.Claims;
using Presence.Configuration;
using Presence.Security;
using Presence.Steam.Insights;
using Presence.Users;
using Serilog;

namespace Presence.Api;

/// <summary>
/// The audit trail: one middleware records every write and sign-in, so a new
/// route is covered without a line of its own; admins read it, nobody edits it.
/// </summary>
internal static class AuditEndpoints
{
    public const string Unknown = "unknown";
    public const string ViaPassword = "password";

    private const string NoRoute = "(no route)";
    private const string SignInItem = "presence:audit-sign-in";
    private const string TargetNameItem = "presence:audit-target-name";
    private const int MaxValueLength = 64;
    private const int MaxPage = AuditLog.MaxEntries / AuditLog.PageSize;

    public static IServiceCollection AddAuditServices(this IServiceCollection services, PresenceOptions options) =>
        services.AddSingleton(serviceProvider => new AuditLog(
            new JsonStateFile<List<AuditEntry>>(options.AuditPath, Log.ForContext<AuditLog>()),
            serviceProvider.GetRequiredService<TimeProvider>()));

    /// <summary>
    /// Between UseAuthentication and UseAuthorization: the user and the route are
    /// known, and the refusals of the authorization (401, 403, a throttled token's 429) are recorded too.
    /// </summary>
    public static IApplicationBuilder UseAuditLog(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (!IsWrite(context.Request.Method))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            bool completed = false;

            try
            {
                await next(context).ConfigureAwait(false);
                completed = true;
            }
            finally
            {
                // A handler that threw answers 500 once the exception reaches the host.
                int status = completed ? context.Response.StatusCode : StatusCodes.Status500InternalServerError;
                DateTimeOffset now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
                context.RequestServices.GetRequiredService<AuditLog>().Add(EntryOf(context, now, status));
            }
        });

    public static void MapAuditEndpoints(this WebApplication app) =>
        app.MapGet("/api/audit", (string? user, string? account, int? page, AuditLog audit) =>
                page is < 1 or > MaxPage
                    ? Results.BadRequest(new { error = $"page must be 1 to {MaxPage}" })
                    : Results.Ok(audit.Query(Blank(user), Blank(account), page ?? 1)))
            .RequireRole(Role.Admin);

    /// <summary>
    /// A sign-in carries no session yet: the route names whom it was for, or
    /// null when no user has that name (the typed name is never recorded).
    /// </summary>
    public static void AttributeSignIn(HttpContext context, UserRecord? user) =>
        context.Items[SignInItem] = new SignInAttempt(user);

    /// <summary>
    /// Names what a write acted on (a user, a token, an integration) when the
    /// route only holds an id or nothing; the endpoint passes a name it checked
    /// or looked up, never a secret.
    /// </summary>
    public static void NameTarget(HttpContext context, string name) =>
        context.Items[TargetNameItem] = Bounded(name);

    private static bool IsWrite(string method) =>
        HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static AuditEntry EntryOf(HttpContext context, DateTimeOffset now, int status)
    {
        (string userId, string username, string role, string via) = ActorOf(context);
        RouteValueDictionary values = context.Request.RouteValues;

        return new AuditEntry(
            now,
            userId,
            username,
            role,
            via,
            context.Request.Method,
            (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? NoRoute,
            RouteValueOf(values, "username"),
            RouteValueOf(values, "id"),
            status,
            ClientOf(AuthEndpoints.ClientOf(context.Request)),
            context.Items[TargetNameItem] as string);
    }

    private static (string UserId, string Username, string Role, string Via) ActorOf(HttpContext context)
    {
        if (context.Items[SignInItem] is SignInAttempt attempt)
        {
            return attempt.User is { } user
                ? (user.Id, user.Username, user.Role.ToString(), ViaPassword)
                : (Unknown, Unknown, string.Empty, ViaPassword);
        }

        ClaimsPrincipal principal = context.User;

        return principal.Identity?.IsAuthenticated == true
            ? (principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? Unknown,
                principal.FindFirstValue(ClaimTypes.Name) ?? Unknown,
                principal.FindFirstValue(ClaimTypes.Role) ?? string.Empty,
                principal.FindFirstValue(SessionAuthenticationHandler.ViaClaim) ?? string.Empty)
            : (Unknown, Unknown, string.Empty, string.Empty);
    }

    private static string? RouteValueOf(RouteValueDictionary values, string name) =>
        values.TryGetValue(name, out object? value) && value is string text ? Bounded(text) : null;

    /// <summary>Values come from the URL or a body: bounded, so a crafted request cannot bloat the file.</summary>
    private static string Bounded(string text) => text[..Math.Min(text.Length, MaxValueLength)];

    private static string ClientOf(string? address) =>
        IPAddress.TryParse(address, out IPAddress? parsed) ? parsed.ToString() : Unknown;

    private sealed record SignInAttempt(UserRecord? User);
}
