using System.Net;
using Xunit;

namespace Presence.Tests;

/// <summary>The container healthcheck's route: anonymous, and it tells nothing but "ok".</summary>
public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Health_WithoutASession_AnswersOkAndNothingElse()
    {
        await using ApiHost host = await ApiHost.StartAsync(withAdmin: false);

        using HttpResponseMessage response = await host.Anonymous().GetAsync(new Uri("/api/health", UriKind.Relative));

        Assert.Equal(
            (HttpStatusCode.OK, """{"status":"ok"}"""),
            (response.StatusCode, await response.Content.ReadAsStringAsync()));
    }
}
