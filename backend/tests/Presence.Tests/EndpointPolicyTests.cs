using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Security;
using Presence.Users;
using Xunit;

namespace Presence.Tests;

/// <summary>One host for the whole role matrix: the requests it sends are all refused, so they change nothing.</summary>
public sealed class RoleMatrixHost : IAsyncLifetime
{
    private ApiHost? _host;

    internal ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    internal Dictionary<Role, HttpClient> Clients { get; } = [];

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync();
        _host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730 });
        Clients[Role.Admin] = _host.Client;
        Clients[Role.Operator] = _host.ClientFor(Role.Operator);
        Clients[Role.Visitor] = _host.ClientFor(Role.Visitor, "alice");
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;
}

/// <summary>
/// Default-deny, checked: every mapped endpoint declares who may call it, the
/// declaration matches this table, and each role below it is refused. An
/// endpoint added without a role (another branch, a new feature) fails here.
/// </summary>
public sealed class EndpointPolicyTests(RoleMatrixHost fixture) : IClassFixture<RoleMatrixHost>
{
    private const string Anonymous = "Anonymous";

    /// <summary>"METHOD route" → who may call it: Anonymous, SignedIn, or the lowest role.</summary>
    private static readonly Dictionary<string, string> Matrix = new()
    {
        ["POST /api/auth/login"] = Anonymous,
        ["GET /api/health"] = Anonymous,
        ["GET /api/users/bootstrap"] = Anonymous,
        ["POST /api/users/bootstrap"] = Anonymous,
        ["POST /api/auth/logout"] = RoleAuthorization.SignedInPolicy,
        ["GET /api/auth/me"] = RoleAuthorization.SignedInPolicy,
        ["GET /api/auth/sessions/"] = RoleAuthorization.SignedInPolicy,
        ["DELETE /api/auth/sessions/{id}"] = RoleAuthorization.SignedInPolicy,
        ["POST /api/auth/sessions/revoke-others"] = RoleAuthorization.SignedInPolicy,
        ["POST /api/accounts/start-all"] = nameof(Role.Operator),
        ["POST /api/accounts/stop-all"] = nameof(Role.Operator),
        ["POST /api/auth/password"] = RoleAuthorization.SignedInPolicy,

        ["GET /api/accounts/stream"] = nameof(Role.Visitor),
        ["GET /api/accounts/"] = nameof(Role.Visitor),
        ["GET /api/accounts/{username}/achievements"] = nameof(Role.Visitor),
        ["GET /api/events"] = nameof(Role.Visitor),
        ["GET /api/apps/{appId:long}/image"] = nameof(Role.Visitor),
        ["GET /api/apps/{appId:long}/achievement/{icon}"] = nameof(Role.Visitor),
        ["GET /api/players/{username}/avatar"] = nameof(Role.Visitor),
        ["GET /api/free-games"] = nameof(Role.Visitor),
        ["GET /api/notifications/"] = nameof(Role.Visitor),
        ["POST /api/notifications/read"] = nameof(Role.Visitor),
        ["GET /api/setup/"] = RoleAuthorization.SignedInPolicy,

        ["PUT /api/accounts/{username}"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/start"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/stop"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/pause"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/resume"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/pin"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/licenses"] = nameof(Role.Operator),
        ["GET /api/apps/search"] = nameof(Role.Operator),
        ["GET /api/apps/catalog"] = nameof(Role.Operator),
        ["POST /api/free-games/refresh"] = nameof(Role.Operator),
        ["POST /api/free-games/auto-claim"] = nameof(Role.Operator),
        ["POST /api/free-games/claim"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/security"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/points"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/points/claim"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/inventory"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/family"] = nameof(Role.Operator),

        ["DELETE /api/accounts/{username}"] = nameof(Role.Admin),
        ["POST /api/accounts/{username}/security/sessions/{id}/revoke"] = nameof(Role.Admin),
        ["POST /api/links/"] = nameof(Role.Admin),
        ["GET /api/links/{id}"] = nameof(Role.Admin),
        ["DELETE /api/links/{id}"] = nameof(Role.Admin),
        ["GET /api/backup"] = nameof(Role.Admin),
        ["GET /api/backup/scheduled"] = nameof(Role.Admin),
        ["POST /api/restore"] = nameof(Role.Admin),
        ["POST /api/setup/disclaimer"] = nameof(Role.Admin),
        ["POST /api/setup/complete"] = nameof(Role.Admin),
        ["GET /api/settings/webhooks/"] = nameof(Role.Admin),
        ["POST /api/settings/webhooks/"] = nameof(Role.Admin),
        ["DELETE /api/settings/webhooks/{id}"] = nameof(Role.Admin),
        ["POST /api/settings/webhooks/{id}/test"] = nameof(Role.Admin),
        ["GET /api/users/"] = nameof(Role.Admin),
        ["POST /api/users/"] = nameof(Role.Admin),
        ["PUT /api/users/{id}"] = nameof(Role.Admin),
        ["POST /api/users/{id}/reset-password"] = nameof(Role.Admin),
        ["DELETE /api/users/{id}"] = nameof(Role.Admin),
        ["GET /api/news"] = nameof(Role.Visitor),
        ["GET /api/news/{appId}"] = nameof(Role.Visitor),
        ["GET /api/player-counts"] = nameof(Role.Visitor),
        ["GET /api/activity/pending"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/keys"] = nameof(Role.Admin),
        ["GET /api/accounts/{username}/wishlist"] = nameof(Role.Visitor),
        ["GET /api/accounts/{username}/playtime"] = nameof(Role.Visitor),
        ["GET /api/accounts/{username}/health"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/progress"] = nameof(Role.Visitor),
        ["GET /api/accounts/{username}/privacy"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/discovery-queue"] = nameof(Role.Visitor),
        ["PUT /api/accounts/{username}/discovery-queue"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/discovery-queue/clear"] = nameof(Role.Admin),
        ["GET /api/accounts/{username}/checklist"] = nameof(Role.Visitor),
        ["GET /api/accounts/{username}/links"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/schedule-preview"] = nameof(Role.Operator),
        ["GET /api/accounts/{username}/profile"] = nameof(Role.Visitor),
        ["PUT /api/accounts/{username}/profile/name"] = nameof(Role.Admin),
        ["GET /api/accounts/{username}/store"] = nameof(Role.Operator),
        ["POST /api/accounts/{username}/free-dlc"] = nameof(Role.Admin),
        ["POST /api/accounts/{username}/claimed-licenses/remove"] = nameof(Role.Admin),
        ["PUT /api/settings/webhooks/{id}"] = nameof(Role.Admin),
        ["GET /api/push/key"] = nameof(Role.Visitor),
        ["GET /api/push/subscriptions"] = nameof(Role.Visitor),
        ["POST /api/push/subscriptions"] = nameof(Role.Visitor),
        ["PUT /api/push/subscriptions/{id}"] = nameof(Role.Visitor),
        ["DELETE /api/push/subscriptions/{id}"] = nameof(Role.Visitor),
        ["POST /api/push/test"] = nameof(Role.Visitor),
        ["POST /api/push/rebind"] = nameof(Role.Visitor),
        ["GET /api/tokens/"] = nameof(Role.Operator),
        ["POST /api/tokens/"] = nameof(Role.Operator),
        ["DELETE /api/tokens/{id}"] = nameof(Role.Operator),
        ["GET /api/audit"] = nameof(Role.Admin),
        ["GET /api/admin/metrics"] = nameof(Role.Admin),
    };

    public static TheoryData<string, string> RefusedCalls()
    {
        TheoryData<string, string> calls = [];
        foreach ((string route, string required) in Matrix)
        {
            foreach (Role caller in Enum.GetValues<Role>().Where(role => Enum.TryParse(required, out Role needed) && role < needed))
            {
                calls.Add(route, caller.ToString());
            }
        }

        return calls;
    }

    public static TheoryData<string> GatedRoutes() =>
        [.. Matrix.Where(pair => pair.Value != Anonymous).Select(pair => pair.Key)];

    public static TheoryData<string> ReadsOpenToTheirRole() =>
        [.. Matrix.Where(pair => pair.Key.StartsWith("GET ", StringComparison.Ordinal) && pair.Key != "GET /api/accounts/stream" && pair.Value != Anonymous)
            .Select(pair => pair.Key)];

    [Fact]
    public void EveryEndpoint_DeclaresItsRoleAndMatchesTheMatrix()
    {
        var mapped = fixture.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                .Select(method => (Route: $"{method} {endpoint.RoutePattern.RawText}", Policy: PolicyOf(endpoint))))
            .ToDictionary(pair => pair.Route, pair => pair.Policy);

        Assert.Equal(
            Matrix.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            mapped.OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(RefusedCalls))]
    public async Task Call_BelowTheRequiredRole_Returns403(string route, string caller)
    {
        ArgumentNullException.ThrowIfNull(route);
        using HttpResponseMessage response = await SendAsync(fixture.Clients[Enum.Parse<Role>(caller)], route);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(GatedRoutes))]
    public async Task Call_WithoutASession_Returns401(string route)
    {
        ArgumentNullException.ThrowIfNull(route);
        using HttpResponseMessage response = await SendAsync(fixture.Host.Anonymous(), route);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(ReadsOpenToTheirRole))]
    public async Task Read_WithTheRequiredRole_IsLetThrough(string route)
    {
        ArgumentNullException.ThrowIfNull(route);
        Role caller = Enum.TryParse(Matrix[route], out Role role) ? role : Role.Visitor;

        using HttpResponseMessage response = await SendAsync(fixture.Clients[caller], route);

        Assert.DoesNotContain(response.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Fact]
    public async Task UnknownRoute_IsDeniedByDefault()
    {
        using HttpResponseMessage anonymous = await fixture.Host.Anonymous().GetAsync(new Uri("/api/not-a-route", UriKind.Relative));
        using HttpResponseMessage visitor = await fixture.Clients[Role.Visitor].GetAsync(new Uri("/api/not-a-route", UriKind.Relative));

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden), (anonymous.StatusCode, visitor.StatusCode));
    }

    private static string PolicyOf(RouteEndpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return Anonymous;
        }

        string? policy = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy).LastOrDefault();
        return policy?.Replace("Role:", string.Empty, StringComparison.Ordinal) ?? "(none: add .RequireRole)";
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string route)
    {
        string[] parts = route.Split(' ');
        string path = parts[1]
            .Replace("{username}", "alice", StringComparison.Ordinal)
            .Replace("{appId:long}", "730", StringComparison.Ordinal)
            .Replace("{icon}", "icon", StringComparison.Ordinal)
            .Replace("{id}", "some-id", StringComparison.Ordinal)
            .Replace("{appId}", "730", StringComparison.Ordinal);

        using HttpRequestMessage request = new(new HttpMethod(parts[0]), path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }
}
