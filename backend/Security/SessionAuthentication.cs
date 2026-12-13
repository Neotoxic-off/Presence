using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Presence.Users;

namespace Presence.Security;

/// <summary>
/// Turns the session token the frontend forwards into the signed-in user,
/// rebuilt from the user store on every request (role, linked accounts).
/// </summary>
internal sealed class SessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    SessionStore sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "PresenceSession";
    public const string SessionHeader = "X-Session-Token";
    public const string AccountClaim = "presence:account";
    public const string MustChangePasswordClaim = "presence:must-change-password";

    /// <summary>The security stamp the session was checked against, so a later credential change can be told apart.</summary>
    public const string StampClaim = "presence:stamp";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers[SessionHeader].FirstOrDefault() is not { Length: > 0 } token)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        return Task.FromResult(sessions.Resolve(token) is { } user
            ? AuthenticateResult.Success(new AuthenticationTicket(PrincipalOf(user), SchemeName))
            : AuthenticateResult.Fail("session expired or revoked"));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Response.WriteAsJsonAsync(new { error = "sign in first" });
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        string error = Context.User.HasClaim(MustChangePasswordClaim, "true")
            ? "change your password first"
            : "your role does not allow this";
        return Response.WriteAsJsonAsync(new { error });
    }

    public static ClaimsPrincipal PrincipalOf(UserRecord user)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(StampClaim, user.SecurityStamp),
            .. user.Accounts.Select(account => new Claim(AccountClaim, account)),
        ];

        if (user.MustChangePassword)
        {
            claims.Add(new Claim(MustChangePasswordClaim, "true"));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
    }
}

/// <summary>
/// Default-deny: an endpoint that declares nothing is admin-only (fallback
/// policy), and a test fails the build of any endpoint without an explicit
/// <see cref="RequireRole{TBuilder}"/>, <see cref="RequireSignedIn{TBuilder}"/> or AllowAnonymous.
/// </summary>
internal static class RoleAuthorization
{
    public const string SignedInPolicy = "SignedIn";

    public static string PolicyOf(Role role) => $"Role:{role}";

    public static IServiceCollection AddRoleAuthorization(this IServiceCollection services)
    {
        services.AddAuthentication(SessionAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null);

        AuthorizationPolicy admin = PolicyFor(Role.Admin);
        AuthorizationBuilder authorization = services.AddAuthorizationBuilder()
            .SetDefaultPolicy(admin)
            .SetFallbackPolicy(admin)
            // Only for what a user needs before anything else: who am I, change password, sign out.
            .AddPolicy(SignedInPolicy, policy => policy.RequireAuthenticatedUser());

        foreach (Role role in Enum.GetValues<Role>())
        {
            authorization.AddPolicy(PolicyOf(role), PolicyFor(role));
        }

        return services;
    }

    /// <summary>
    /// Opens the endpoint to <paramref name="role"/> and every role above it.
    /// A route with a <c>{username}</c> answers 404 to a visitor for an account
    /// not linked to them, the same as for one that does not exist.
    /// </summary>
    public static TBuilder RequireRole<TBuilder>(this TBuilder builder, Role role)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(PolicyOf(role)).AddEndpointFilter(OutOfScopeIsNotFoundAsync);

    public static TBuilder RequireSignedIn<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(SignedInPolicy);

    private static AuthorizationPolicy PolicyFor(Role role) =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireRole(Enum.GetValues<Role>().Where(candidate => candidate >= role).Select(candidate => candidate.ToString()))
            .RequireAssertion(context => !context.User.HasClaim(SessionAuthenticationHandler.MustChangePasswordClaim, "true"))
            .Build();

    private static async ValueTask<object?> OutOfScopeIsNotFoundAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;

        return http.Request.RouteValues.TryGetValue("username", out object? value)
            && value is string username
            && !AccountScope.Of(http.User).Includes(username)
                ? Results.NotFound()
                : await next(context).ConfigureAwait(false);
    }
}

/// <summary>The Steam accounts a user may see: all of them, or a visitor's linked ones.</summary>
internal sealed class AccountScope
{
    private static readonly AccountScope Everything = new(null);

    private readonly HashSet<string>? _accounts;

    private AccountScope(HashSet<string>? accounts) => _accounts = accounts;

    /// <summary>True for a visitor: their lists are filtered and their account views stripped.</summary>
    public bool IsLimited => _accounts is not null;

    /// <summary>Only an operator or an admin sees everything; any other principal sees what it is linked to.</summary>
    public static AccountScope Of(ClaimsPrincipal user) =>
        user.IsInRole(nameof(Role.Admin)) || user.IsInRole(nameof(Role.Operator))
            ? Everything
            : new AccountScope(user.FindAll(SessionAuthenticationHandler.AccountClaim)
                .Select(claim => claim.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>The same rule from the stored user, for work done outside a request.</summary>
    public static AccountScope Of(UserRecord user) =>
        user.Role is Role.Admin or Role.Operator
            ? Everything
            : new AccountScope(user.Accounts.ToHashSet(StringComparer.OrdinalIgnoreCase));

    public bool Includes(string? username) =>
        _accounts is null || (username is not null && _accounts.Contains(username));
}
