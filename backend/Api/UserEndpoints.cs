using System.Security.Claims;
using System.Security.Cryptography;
using Presence.Accounts;
using Presence.Notifications;
using Presence.Security;
using Presence.Users;

namespace Presence.Api;

/// <summary>A user as the Settings page sees it: never the hash, the stamp or a session token.</summary>
internal sealed record UserDto(
    string Id,
    string Username,
    string Role,
    IReadOnlyList<string> Accounts,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool MustChangePassword,
    DateTimeOffset? LastSignInAt,
    bool TemporaryPasswordExpired)
{
    public static UserDto From(UserRecord user, SessionStore sessions, UserStore users) =>
        new(
            user.Id,
            user.Username,
            user.Role.ToString(),
            user.Accounts,
            user.CreatedAt,
            user.UpdatedAt,
            user.MustChangePassword,
            sessions.LastSignInOf(user.Id),
            users.HasExpiredPassword(user));
}

internal sealed record NewUserRequest(string? Username, string? Role, string[]? Accounts);

internal sealed record UpdateUserRequest(string? Role, string[]? Accounts);

internal sealed record BootstrapRequest(string? Code, string? Username, string? Password);

/// <summary>A created or reset user, with the temporary password shown this once.</summary>
internal sealed record TemporaryPasswordDto(UserDto User, string TemporaryPassword);

/// <summary>
/// Users and roles (admin only) and the bootstrap of the first admin. The
/// bootstrap lives under /api/users so it never collides with /api/setup.
/// </summary>
internal static class UserEndpoints
{
    private const string TemporaryAlphabet = "abcdefghijkmnpqrstuvwxyz23456789";
    private const string OwnAccount = "manage your own account from the user menu";

    public static void MapUserEndpoints(this WebApplication app)
    {
        app.MapGet("/api/users/bootstrap", (UserStore users) => Results.Ok(new { needed = users.IsEmpty }))
            .AllowAnonymous();

        app.MapPost("/api/users/bootstrap", (
                BootstrapRequest request,
                HttpRequest http,
                UserStore users,
                SessionStore sessions,
                BootstrapCode code,
                LoginThrottle throttle) =>
                Bootstrap(request, http, users, sessions, code, throttle))
            .AllowAnonymous();

        RouteGroupBuilder group = app.MapGroup("/api/users")
            .RequireRole(Role.Admin)
            .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);

        group.MapGet("/", (UserStore users, SessionStore sessions) =>
            Results.Ok(users.GetAll().Select(user => UserDto.From(user, sessions, users))));

        group.MapPost("/", (NewUserRequest request, HttpContext http, UserStore users, SessionStore sessions, IAccountRepository accounts) =>
        {
            if (!UserRules.IsValidUsername(request.Username))
            {
                return Results.BadRequest(new { error = UserRules.UsernameError });
            }

            AuditEndpoints.NameTarget(http, request.Username);

            if (RoleAndAccountsOf(request.Role, request.Accounts, accounts) is not { } valid)
            {
                return InvalidRoleOrAccounts(request.Role, request.Accounts, accounts);
            }

            string temporary = TemporaryPassword();
            (UserChange change, UserRecord? user) = users.Add(
                request.Username,
                PasswordHasher.Hash(temporary),
                valid.Role,
                valid.Accounts,
                mustChangePassword: true,
                UserRules.TemporaryPasswordLifetime);

            return change switch
            {
                UserChange.Done when user is not null => Results.Created(
                    $"/api/users/{user.Id}", new TemporaryPasswordDto(UserDto.From(user, sessions, users), temporary)),
                UserChange.UsernameTaken => Results.Conflict(new { error = "that username is taken" }),
                _ => NotSaved(),
            };
        });

        group.MapPut("/{id}", (
            string id, UpdateUserRequest request, HttpContext http, UserStore users, SessionStore sessions, IAccountRepository accounts) =>
        {
            NameTarget(http, users, id);

            if (id == AuthEndpoints.UserIdOf(http.User))
            {
                return Results.BadRequest(new { error = OwnAccount });
            }

            if (RoleAndAccountsOf(request.Role, request.Accounts, accounts) is not { } valid)
            {
                return InvalidRoleOrAccounts(request.Role, request.Accounts, accounts);
            }

            return Outcome(users.Update(id, valid.Role, valid.Accounts), () => users.FindById(id) is { } user
                ? Results.Ok(UserDto.From(user, sessions, users))
                : Results.NotFound());
        });

        group.MapPost("/{id}/reset-password", (
            string id, HttpContext http, UserStore users, SessionStore sessions, PushSubscriptionStore phones) =>
        {
            NameTarget(http, users, id);

            if (id == AuthEndpoints.UserIdOf(http.User))
            {
                return Results.BadRequest(new { error = OwnAccount });
            }

            string temporary = TemporaryPassword();

            // A reset ends every session: the phones they signed in on stop getting pushes too.
            UserChange change = users.SetPassword(
                id, PasswordHasher.Hash(temporary), mustChangePassword: true, expiresAfter: UserRules.TemporaryPasswordLifetime);

            return Outcome(change, () =>
            {
                phones.RemoveUser(id);
                return users.FindById(id) is { } user
                    ? Results.Ok(new TemporaryPasswordDto(UserDto.From(user, sessions, users), temporary))
                    : Results.NotFound();
            });
        });

        group.MapDelete("/{id}", (string id, HttpContext http, UserStore users, PushSubscriptionStore phones) =>
        {
            NameTarget(http, users, id);

            return id == AuthEndpoints.UserIdOf(http.User)
                ? Results.BadRequest(new { error = OwnAccount })
                : Outcome(users.Delete(id), () =>
                {
                    phones.RemoveUser(id);
                    return Results.NoContent();
                });
        });
    }

    /// <summary>Names the user <paramref name="id"/> in the audit, looked up before a delete makes it unknown.</summary>
    private static void NameTarget(HttpContext http, UserStore users, string id)
    {
        if (users.FindById(id) is { } target)
        {
            AuditEndpoints.NameTarget(http, target.Username);
        }
    }

    public static IResult NotSaved() => Results.Json(
        new { error = "could not save the user list: check the data folder" },
        statusCode: StatusCodes.Status500InternalServerError);

    private static IResult Bootstrap(
        BootstrapRequest request,
        HttpRequest http,
        UserStore users,
        SessionStore sessions,
        BootstrapCode code,
        LoginThrottle throttle)
    {
        // Closed for good once anyone exists: answered like a route that is not there.
        if (!users.IsEmpty)
        {
            return Results.NotFound();
        }

        // One bucket for every name: the code is the secret, not the name.
        string? client = AuthEndpoints.ClientOf(http);

        if (throttle.WaitFor(null, client, LoginThrottle.SetupCode) is { Ticks: > 0 } wait)
        {
            return AuthEndpoints.TooMany(http, wait);
        }

        if (!code.Matches(request.Code))
        {
            throttle.RecordFailure(null, client, LoginThrottle.SetupCode);
            return Results.Json(new { error = "wrong setup code: copy it from the Presence logs" }, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!UserRules.IsValidUsername(request.Username))
        {
            return Results.BadRequest(new { error = UserRules.UsernameError });
        }

        if (!UserRules.IsValidPassword(request.Password))
        {
            return Results.BadRequest(new { error = UserRules.PasswordError });
        }

        (UserChange change, UserRecord? admin) = users.AddFirstAdmin(request.Username, PasswordHasher.Hash(request.Password));

        if (change == UserChange.Closed)
        {
            return Results.NotFound();
        }

        if (admin is null)
        {
            return NotSaved();
        }

        code.Invalidate();
        return Results.Ok(new { token = sessions.Create(admin, AuthEndpoints.DeviceOf(http)) });
    }

    private sealed record RoleAndAccounts(Role Role, IReadOnlyList<string> Accounts);

    /// <summary>The role, and for a visitor the linked accounts as stored (one per account, each must exist).</summary>
    private static RoleAndAccounts? RoleAndAccountsOf(string? roleName, string[]? requested, IAccountRepository accounts)
    {
        if (UserRules.ParseRole(roleName) is not { } role)
        {
            return null;
        }

        if (role != Role.Visitor)
        {
            return new RoleAndAccounts(role, []);
        }

        var found = (requested ?? [])
            .Select(username => string.IsNullOrWhiteSpace(username) ? null : accounts.Find(username.Trim()))
            .ToList();

        return found.Count is >= 1 and <= UserRules.MaxLinkedAccounts && found.All(account => account is not null)
            ? new RoleAndAccounts(role, [.. found.OfType<AccountRecord>().Select(account => account.Username).Distinct(StringComparer.OrdinalIgnoreCase)])
            : null;
    }

    private static IResult InvalidRoleOrAccounts(string? roleName, string[]? requested, IAccountRepository accounts) =>
        Results.BadRequest(new
        {
            error = UserRules.ParseRole(roleName) is null
                ? "role must be Admin, Operator or Visitor"
                : (requested ?? []).FirstOrDefault(username => string.IsNullOrWhiteSpace(username) || accounts.Find(username.Trim()) is null) is { } unknown
                    ? $"no Steam account named '{unknown}'"
                    : $"a visitor needs 1 to {UserRules.MaxLinkedAccounts} linked Steam accounts",
        });

    private static IResult Outcome(UserChange change, Func<IResult> done) => change switch
    {
        UserChange.Done => done(),
        UserChange.NotFound => Results.NotFound(),
        UserChange.LastAdmin => Results.Conflict(new { error = "this is the last admin: make another user admin first" }),
        _ => NotSaved(),
    };

    /// <summary>About 100 bits, grouped for reading aloud; the user must change it at first sign-in.</summary>
    private static string TemporaryPassword() =>
        string.Join('-', Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString(TemporaryAlphabet, 5)));
}
