using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Presence.Tests;

/// <summary>One fresh <see cref="ApiHost"/> per test, plus readers for the JSON bodies it answers.</summary>
public abstract class ApiTest : IAsyncLifetime
{
    private ApiHost? _host;

    private protected ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public virtual async Task InitializeAsync() => _host = await StartHostAsync();

    private protected virtual Task<ApiHost> StartHostAsync() => ApiHost.StartAsync();

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    private protected static async Task<string?> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();

    private protected static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();
}
