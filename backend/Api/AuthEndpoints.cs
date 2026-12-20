using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using Presence.Notifications;
using Presence.Security;
using Presence.Users;

namespace Presence.Api;

internal sealed record LoginRequest(string? Username, string? Password);

internal sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>Who is signed in, as the UI needs it, plus the running Presence version.</summary>
internal sealed record MeDto(string Id, string Username, string Role, IReadOnlyList<string> Accounts, bool MustChangePassword, string Version)
{
    // The Docker build sets it from the VERSION file; Presence.csproj defaults it to "dev".
    private static readonly string AppVersion =
        typeof(MeDto).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

    public static MeDto From(UserRecord user) =>
        new(user.Id, user.Username, user.Role.ToString(), user.Accounts, user.MustChangePassword, AppVersion);
}

/// <summary>Sign-in, sign-out, who am I and the own password change.</summary>
internal static class AuthEndpoints
{
    /// <summary>
    /// Set only by the frontend's login route: the backend listens on loopback, and
    /// the frontend builds its outgoing headers from scratch, so a browser cannot.
    /// </summary>
    public const string ClientAddressHeader = "X-Presence-Client-Ip";

    public const string WrongCredentials = "wrong username or password";
    public const string TooManyAttempts = "too many failed sign-in attempts, try again later";

    /// <summary>The address the frontend saw, or null: the throttle groups those under one client.</summary>
    public static string? ClientOf(HttpRequest request) => request.Headers[ClientAddressHeader].FirstOrDefault();

    /// <summary>Checked before comparing: otherwise a slowed-down guesser could still tell a right guess from a wrong one.</summary>
    public static IResult TooMany(HttpRequest request, TimeSpan wait)
    {
        request.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return Results.Json(new { error = TooManyAttempts }, statusCode: StatusCodes.Status429TooManyRequests);
    }

    public static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/api/auth/login", (LoginRequest? request, HttpRequest http, UserStore users, SessionStore sessions, LoginThrottle throttle) =>
                Login(request, http, users, sessions, throttle))
            .AllowAnonymous();

        app.MapPost("/api/auth/logout", (HttpRequest http, SessionStore sessions) =>
            {
                sessions.Revoke(http.Headers[SessionAuthenticationHandler.SessionHeader].ToString());
                return Results.NoContent();
            })
            .RequireSignedIn();

        app.MapGet("/api/auth/me", (ClaimsPrincipal principal, UserStore users) =>
                users.FindById(UserIdOf(principal)) is { } user ? Results.Ok(MeDto.From(user)) : Results.NotFound())
            .RequireSignedIn();

        app.MapPost("/api/auth/password", (
                ChangePasswordRequest request,
                ClaimsPrincipal principal,
                HttpRequest http,
                UserStore users,
                SessionStore sessions,
                LoginThrottle throttle) =>
                ChangePassword(request, principal, http, users, sessions, throttle))
            .RequireSignedIn()
            .AddEndpointFilter(KeepOnlyThisBrowserPushesAsync);
    }

    /// <summary>A changed password signs the user's other browsers out: they stop getting pushes too.</summary>
    private static async ValueTask<object?> KeepOnlyThisBrowserPushesAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        object? result = await next(context).ConfigureAwait(false);

        if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status204NoContent })
        {
            HttpContext http = context.HttpContext;
            http.RequestServices.GetRequiredService<PushSubscriptionStore>()
                .KeepOnlySession(UserIdOf(http.User), SessionEndpoints.SessionIdOf(http.Request));
        }

        return result;
    }

    /// <summary>The browser's User-Agent, forwarded by the frontend's sign-in route: the label of the new session.</summary>
    public static string? DeviceOf(HttpRequest http) => http.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null;

    public static string UserIdOf(ClaimsPrincipal principal) =>
        principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

    private static IResult Login(
        LoginRequest? request,
        HttpRequest http,
        UserStore users,
        SessionStore sessions,
        LoginThrottle throttle)
    {
        string? username = request?.Username;
        string? client = ClientOf(http);
        UserRecord? user = UserRules.IsValidUsername(username) ? users.FindByUsername(username) : null;
        AuditEndpoints.AttributeSignIn(http.HttpContext, user);

        if (throttle.WaitFor(username, client) is { Ticks: > 0 } wait)
        {
            return TooMany(http, wait);
        }

        string password = request?.Password is { Length: <= UserRules.MaxPasswordLength } given ? given : string.Empty;

        bool verified = user is null
            ? PasswordHasher.VerifyDecoy(password)
            : PasswordHasher.Verify(password, user.PasswordHash);

        // An expired temporary password answers like a wrong one, after the same hashing work.
        if (!verified || user is null || users.HasExpiredPassword(user))
        {
            throttle.RecordFailure(username, client);
            return Results.Json(new { error = WrongCredentials }, statusCode: StatusCodes.Status401Unauthorized);
        }

        throttle.RecordSuccess(username);
        return Results.Ok(new { token = sessions.Create(user, DeviceOf(http)), user.MustChangePassword });
    }

    /// <summary>Internal so a test can land a credential change between the session check and this handler.</summary>
    internal static IResult ChangePassword(
        ChangePasswordRequest request,
        ClaimsPrincipal principal,
        HttpRequest http,
        UserStore users,
        SessionStore sessions,
        LoginThrottle throttle)
    {
        if (SessionAuthenticationHandler.IsApiToken(principal))
        {
            return Results.Json(new { error = "an API token cannot change a password" }, statusCode: StatusCodes.Status403Forbidden);
        }

        if (users.FindById(UserIdOf(principal)) is not { } user)
        {
            return Results.NotFound();
        }

        // The stamp this session was signed in with: a reset or role change since then revoked it.
        string sessionStamp = principal.FindFirstValue(SessionAuthenticationHandler.StampClaim) ?? string.Empty;

        if (user.SecurityStamp != sessionStamp)
        {
            return AccountChanged();
        }

        string? client = ClientOf(http);

        if (throttle.WaitFor(user.Username, client) is { Ticks: > 0 } wait)
        {
            return TooMany(http, wait);
        }

        if (request.CurrentPassword is not { Length: <= UserRules.MaxPasswordLength } current
            || !PasswordHasher.Verify(current, user.PasswordHash))
        {
            throttle.RecordFailure(user.Username, client);
            return Results.BadRequest(new { error = "the current password is wrong" });
        }

        if (!UserRules.IsValidPassword(request.NewPassword))
        {
            return Results.BadRequest(new { error = UserRules.PasswordError });
        }

        if (request.NewPassword == current)
        {
            return Results.BadRequest(new { error = "the new password must differ from the current one" });
        }

        (UserChange change, UserRecord? changed) =
            users.ChangeOwnPassword(user.Id, sessionStamp, PasswordHasher.Hash(request.NewPassword));

        if (change == UserChange.NotFound)
        {
            return AccountChanged();
        }

        if (change != UserChange.Done || changed is null)
        {
            return UserEndpoints.NotSaved();
        }

        sessions.Rebind(http.Headers[SessionAuthenticationHandler.SessionHeader].ToString(), changed);
        return Results.NoContent();
    }

    private static IResult AccountChanged() =>
        Results.Json(new { error = "your account changed meanwhile: sign in again" }, statusCode: StatusCodes.Status401Unauthorized);
}
