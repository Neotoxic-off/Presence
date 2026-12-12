using System.Net;
using System.Text.Json;
using Presence.Accounts;
using Xunit;

namespace Presence.Tests;

/// <summary>The first-run wizard API on a real host: the full path, the existing-instance shortcut and every refusal.</summary>
public sealed class SetupEndpointsTests : ApiTest
{
    private static Uri Path(string path) => new(path, UriKind.Relative);

    [Fact]
    public async Task Get_OnAFreshInstance_HasNoDate()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(Path("/api/setup"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"disclaimerAcceptedAt":null,"completedAt":null}""", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Disclaimer_WithoutAccounts_LeavesTheWizardOpen()
    {
        using HttpResponseMessage response = await PostAsync("/api/setup/disclaimer");

        JsonElement state = await JsonOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            (JsonValueKind.String, JsonValueKind.Null),
            (state.GetProperty("disclaimerAcceptedAt").ValueKind, state.GetProperty("completedAt").ValueKind));
    }

    [Fact]
    public async Task Disclaimer_OnAnInstanceWithAccounts_ClosesTheSetup()
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AutoStart = false });

        using HttpResponseMessage response = await PostAsync("/api/setup/disclaimer");

        JsonElement state = await JsonOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            state.GetProperty("disclaimerAcceptedAt").GetDateTimeOffset(),
            state.GetProperty("completedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Complete_BeforeTheDisclaimer_Returns409()
    {
        using HttpResponseMessage response = await PostAsync("/api/setup/complete");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("accept the disclaimer first", await ErrorOf(response));
    }

    [Fact]
    public async Task Complete_AfterTheDisclaimer_ReturnsTheClosedStateThatGetThenReads()
    {
        using HttpResponseMessage accepted = await PostAsync("/api/setup/disclaimer");

        using HttpResponseMessage response = await PostAsync("/api/setup/complete");

        string completed = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.String, JsonDocument.Parse(completed).RootElement.GetProperty("completedAt").ValueKind);
        Assert.Equal(completed, await Host.Client.GetStringAsync(Path("/api/setup")));
    }

    [Fact]
    public async Task Disclaimer_WhenTheStateCannotBeSaved_Returns500()
    {
        Directory.CreateDirectory(System.IO.Path.Combine(Host.DataDirectory, "setup.json"));

        using HttpResponseMessage response = await PostAsync("/api/setup/disclaimer");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("could not save the setup state: check the data folder", await ErrorOf(response));
    }

    [Fact]
    public async Task Get_WithoutASession_Returns401()
    {
        using HttpClient anonymous = new() { BaseAddress = Host.Client.BaseAddress };

        using HttpResponseMessage response = await anonymous.GetAsync(Path("/api/setup"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Complete_WithoutASession_Returns401AndClosesNothing()
    {
        using HttpClient anonymous = new() { BaseAddress = Host.Client.BaseAddress };
        using HttpResponseMessage accepted = await PostAsync("/api/setup/disclaimer");

        using HttpResponseMessage response = await anonymous.PostAsync(Path("/api/setup/complete"), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.EndsWith("\"completedAt\":null}", await Host.Client.GetStringAsync(Path("/api/setup")), StringComparison.Ordinal);
    }

    private Task<HttpResponseMessage> PostAsync(string path) => Host.Client.PostAsync(Path(path), null);
}
