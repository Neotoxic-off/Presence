using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Presence.Security;
using Presence.Users;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The first admin: only with the one-time code from the logs, only once, only while no user exists.</summary>
public sealed class BootstrapTests : IAsyncLifetime
{
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync() => _host = await ApiHost.StartAsync(withAdmin: false);

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    [Fact]
    public async Task State_WithNoUser_SaysNeeded()
    {
        JsonElement state = await Host.Anonymous().GetFromJsonAsync<JsonElement>(new Uri("/api/users/bootstrap", UriKind.Relative));

        Assert.True(state.GetProperty("needed").GetBoolean());
    }

    [Fact]
    public async Task Create_WithTheCode_MakesAnAdminAndSignsThemIn()
    {
        string code = Host.Bootstrap.Issue();

        using HttpResponseMessage response = await CreateAsync(code.Replace("-", " ", StringComparison.Ordinal));
        string token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString() ?? string.Empty;
        using HttpResponseMessage users = await Host.SignedIn(token).GetAsync(new Uri("/api/users", UriKind.Relative));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (response.StatusCode, users.StatusCode));
        Assert.Equal(Role.Admin, Host.Users.FindByUsername("owner")?.Role);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AAAA-BBBB-CCCC-DDDD-EEEE-FFFF")]
    public async Task Create_WithAWrongCode_IsRefused(string code)
    {
        Host.Bootstrap.Issue();

        using HttpResponseMessage response = await CreateAsync(code);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(Host.Users.IsEmpty);
    }

    [Fact]
    public async Task Create_PastTheFreeWrongCodes_WaitsWhateverTheName()
    {
        string code = Host.Bootstrap.Issue();
        for (int attempt = 0; attempt < LoginThrottle.FreeFailuresPerName; attempt++)
        {
            using HttpResponseMessage wrong = await CreateAsync("AAAA-BBBB-CCCC-DDDD-EEEE-FFFF", $"owner{attempt}");
        }

        using HttpResponseMessage response = await CreateAsync(code, "someone-else");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.True(Host.Users.IsEmpty);
    }

    [Fact]
    public async Task Create_BeforeAnyCodeWasIssued_IsRefused()
    {
        using HttpResponseMessage response = await CreateAsync("");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_ASecondTime_IsClosedEvenWithTheSameCode()
    {
        string code = Host.Bootstrap.Issue();
        using HttpResponseMessage first = await CreateAsync(code);

        using HttpResponseMessage second = await CreateAsync(code, "intruder");
        JsonElement state = await Host.Anonymous().GetFromJsonAsync<JsonElement>(new Uri("/api/users/bootstrap", UriKind.Relative));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NotFound), (first.StatusCode, second.StatusCode));
        Assert.False(state.GetProperty("needed").GetBoolean());
        Assert.Null(Host.Users.FindByUsername("intruder"));
    }

    [Fact]
    public async Task Create_WithAShortPassword_KeepsTheCodeOpen()
    {
        string code = Host.Bootstrap.Issue();

        using HttpResponseMessage refused = await CreateAsync(code, password: "too-short");
        using HttpResponseMessage accepted = await CreateAsync(code);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK), (refused.StatusCode, accepted.StatusCode));
    }

    [Fact]
    public void Matches_AfterInvalidate_IsFalse()
    {
        BootstrapCode bootstrap = new();
        string code = bootstrap.Issue();

        bootstrap.Invalidate();

        Assert.False(bootstrap.Matches(code));
    }

    [Fact]
    public void Issue_ReplacesThePreviousCode()
    {
        BootstrapCode bootstrap = new();
        string old = bootstrap.Issue();

        string current = bootstrap.Issue();

        Assert.Equal((false, true), (bootstrap.Matches(old), bootstrap.Matches(current)));
        Assert.Matches("^([A-Z2-9]{4}-){5}[A-Z2-9]{4}$", current);
    }

    [Fact]
    public void IssueAndLogIfNeeded_WithAUser_IssuesNothing()
    {
        BootstrapCode bootstrap = new();
        Host.Users.Add("someone", ApiHost.PasswordHash, Role.Admin, [], mustChangePassword: false);

        bootstrap.IssueAndLogIfNeeded(Host.Users, Logger.None);

        Assert.False(bootstrap.Matches(""));
    }

    private Task<HttpResponseMessage> CreateAsync(string code, string username = "owner", string password = ApiHost.Password) =>
        Host.Anonymous().PostAsJsonAsync(new Uri("/api/users/bootstrap", UriKind.Relative), new { code, username, password });
}
