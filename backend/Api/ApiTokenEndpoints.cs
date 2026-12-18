using System.Security.Claims;
using Presence.Configuration;
using Presence.Security;
using Presence.Steam.Insights;
using Presence.Users;
using Serilog;

namespace Presence.Api;

internal sealed record NewApiTokenRequest(string? Name, string? Role, int? ExpiresInDays);

/// <summary>A token as the Settings page lists it: never the hash, the stamp or the secret.</summary>
internal sealed record ApiTokenDto(
    string Id,
    string Name,
    string UserId,
    string Username,
    string Role,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt,
    string Tail)
{
    public static ApiTokenDto From(ApiToken token, string username) =>
        new(token.Id, token.Name, token.UserId, username, token.Role.ToString(), token.CreatedAt, token.ExpiresAt, token.LastUsedAt, token.Tail);
}

/// <summary>A new token, with the secret shown this once.</summary>
internal sealed record NewApiTokenDto(ApiTokenDto ApiToken, string Token);

/// <summary>
/// API tokens, managed from a signed-in browser only: a token can neither
/// mint, list nor revoke tokens. Users see and revoke their own, admins all.
/// </summary>
internal static class ApiTokenEndpoints
{
    public const int MaxNameLength = 64;
    public const int DefaultDays = 90;
    public const int MaxDays = 365;

    public static IServiceCollection AddApiTokenServices(this IServiceCollection services, PresenceOptions options) =>
        services.AddSingleton(serviceProvider => new ApiTokenStore(
            new JsonStateFile<List<ApiToken>>(options.ApiTokensPath, Log.ForContext<ApiTokenStore>()),
            serviceProvider.GetRequiredService<UserStore>(),
            serviceProvider.GetRequiredService<TimeProvider>()));

    /// <summary>Before UseAuthentication: a request carrying a session and a token is ambiguous, so it is refused.</summary>
    public static IApplicationBuilder UseSingleCredential(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            IHeaderDictionary headers = context.Request.Headers;

            if (!string.IsNullOrEmpty(headers[SessionAuthenticationHandler.SessionHeader])
                && !string.IsNullOrEmpty(headers[SessionAuthenticationHandler.ApiTokenHeader]))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { error = "send a session or an API token, not both" }).ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });

    public static void MapApiTokenEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/tokens")
            .RequireRole(Role.Operator)
            .AddEndpointFilter(SessionOnlyAsync);

        group.MapGet("/", (ClaimsPrincipal principal, ApiTokenStore tokens, UserStore users) =>
            Results.Ok(VisibleTo(principal, tokens).Select(token => ApiTokenDto.From(token, users.FindById(token.UserId)?.Username ?? AuditEndpoints.Unknown))));

        group.MapPost("/", Create);

        group.MapDelete("/{id}", (string id, ClaimsPrincipal principal, ApiTokenStore tokens) =>
            VisibleTo(principal, tokens).Any(token => token.Id == id) && tokens.Revoke(id)
                ? Results.NoContent()
                : Results.NotFound());
    }

    private static IResult Create(NewApiTokenRequest request, HttpContext http, UserStore users, ApiTokenStore tokens)
    {
        ClaimsPrincipal principal = http.User;

        // Checked against the stamp the session was signed in with: a token minted after a reset would outlive it.
        if (users.FindById(AuthEndpoints.UserIdOf(principal)) is not { } user
            || user.SecurityStamp != principal.FindFirstValue(SessionAuthenticationHandler.StampClaim))
        {
            return Results.Json(new { error = "your account changed meanwhile: sign in again" }, statusCode: StatusCodes.Status401Unauthorized);
        }

        string name = request.Name?.Trim() ?? string.Empty;

        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
        {
            return Results.BadRequest(new { error = $"name must be 1 to {MaxNameLength} characters" });
        }

        if (UserRules.ParseRole(request.Role) is not { } role || role == Role.Visitor)
        {
            return Results.BadRequest(new { error = "role must be Admin or Operator" });
        }

        if (role > user.Role)
        {
            return Results.BadRequest(new { error = "a token cannot have a higher role than yours" });
        }

        if (request.ExpiresInDays is < 1 or > MaxDays)
        {
            return Results.BadRequest(new { error = $"expiresInDays must be 1 to {MaxDays}" });
        }

        AuditEndpoints.NameTarget(http, name);
        (string secret, ApiToken token) = tokens.Create(user, name, role, TimeSpan.FromDays(request.ExpiresInDays ?? DefaultDays));

        return Results.Created($"/api/tokens/{token.Id}", new NewApiTokenDto(ApiTokenDto.From(token, user.Username), secret));
    }

    private static IEnumerable<ApiToken> VisibleTo(ClaimsPrincipal principal, ApiTokenStore tokens)
    {
        string userId = AuthEndpoints.UserIdOf(principal);
        bool admin = principal.IsInRole(nameof(Role.Admin));

        return tokens.List().Where(token => admin || token.UserId == userId);
    }

    /// <summary>
    /// For what must never be done with a token: managing tokens, users, backups
    /// and integrations, linking an account, deleting one. A token could otherwise
    /// mint a password, a session or a webhook that outlives it.
    /// </summary>
    internal static async ValueTask<object?> SessionOnlyAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        SessionAuthenticationHandler.IsApiToken(context.HttpContext.User)
            ? Results.Json(new { error = "this needs a signed-in browser, not an API token" }, statusCode: StatusCodes.Status403Forbidden)
            : await next(context).ConfigureAwait(false);
}
