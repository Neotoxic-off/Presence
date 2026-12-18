using System.Net;
using Presence.Steam;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>App id to store name, cached on disk; a failed lookup waits an hour before the next, and never reaches the disk.</summary>
public sealed class GameNameResolverTests : IDisposable
{
    private const string PortalDetails = """{"400":{"success":true,"data":{"name":"Portal"}}}""";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-names-").FullName;
    private readonly StubHttp _store = new(_ => StubHttp.Json(PortalDetails));
    private readonly ManualClock _clock = new();

    private string CachePath => Path.Combine(_directory, "data", "gamenames.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task FetchAsync_StoresTheNameForGetName()
    {
        GameNameResolver resolver = Open();

        await resolver.FetchAsync(400);

        Assert.Equal("Portal", resolver.GetName(400));
        Assert.Equal(
            "https://store.steampowered.com/api/appdetails?appids=400&filters=basic",
            Assert.Single(_store.Requests).Uri?.ToString());
    }

    [Fact]
    public async Task GetName_AfterARestart_ComesFromTheCacheWithoutAsking()
    {
        await Open().FetchAsync(400);
        StubHttp silent = new();

        string? name = new GameNameResolver(CachePath, silent.CreateClient(string.Empty), _clock, Logger.None).GetName(400);

        Assert.Equal("Portal", name);
        Assert.Empty(silent.Requests);
    }

    [Fact]
    public async Task Reload_AfterTheFileWasReplaced_ServesTheNewNames()
    {
        StubHttp silent = new();
        GameNameResolver resolver = new(CachePath, silent.CreateClient(string.Empty), _clock, Logger.None);
        await Open().FetchAsync(400);

        resolver.Reload();

        Assert.Equal("Portal", resolver.GetName(400));
        Assert.Empty(silent.Requests);
    }

    [Theory]
    [InlineData("""{"400":{"success":false}}""")]
    [InlineData("""{"400":{"success":true}}""")]
    [InlineData("""{"400":{"success":true,"data":{}}}""")]
    [InlineData("""{"400":{"success":true,"data":{"name":null}}}""")]
    [InlineData("""{"other":{}}""")]
    [InlineData("""{}""")]
    public async Task FetchAsync_WithoutANameInTheAnswer_CachesTheMiss(string body)
    {
        _store.Respond = _ => StubHttp.Json(body);
        GameNameResolver resolver = Open();

        await resolver.FetchAsync(400);

        Assert.Null(resolver.GetName(400));
        Assert.Single(_store.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>not json</html>")]
    public async Task FetchAsync_WhenTheStoreFails_WaitsBeforeAskingAgain(HttpStatusCode status, string body)
    {
        _store.Respond = _ => StubHttp.Json(body, status);
        GameNameResolver resolver = Open();

        await resolver.FetchAsync(400);

        Assert.Null(resolver.GetName(400));
        Assert.Single(_store.Requests);
    }

    [Fact]
    public async Task FetchAsync_AfterAFailedLookup_DoesNotSaveTheMiss()
    {
        GameNameResolver resolver = Open();
        _store.Respond = _ => throw new HttpRequestException("rate limited");
        await resolver.FetchAsync(400);
        _store.Respond = _ => StubHttp.Json("""{"620":{"success":true,"data":{"name":"Portal 2"}}}""");

        await resolver.FetchAsync(620);

        Assert.DoesNotContain("\"400\"", await File.ReadAllTextAsync(CachePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetName_AnHourAfterAFailedLookup_LooksItUpAgain()
    {
        GameNameResolver resolver = Open();
        _store.Respond = _ => throw new HttpRequestException("rate limited");
        await resolver.FetchAsync(400);
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.Respond = _ =>
        {
            asked.TrySetResult();
            throw new HttpRequestException("still offline");
        };
        _clock.Advance(TimeSpan.FromHours(1));

        Assert.Null(resolver.GetName(400));

        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task GetName_ForAnUnknownApp_ReturnsNullAndLooksItUp()
    {
        TaskCompletionSource<string?> asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.Respond = request =>
        {
            asked.TrySetResult(request.RequestUri?.ToString());
            throw new HttpRequestException("offline"); // a miss is not written to disk, so cleanup cannot race it
        };

        string? name = Open().GetName(400);

        Assert.Null(name);
        Assert.Contains("appids=400", await asked.Task.WaitAsync(TimeSpan.FromSeconds(10)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    public void Constructor_WithAnUnreadableCache_StartsEmpty(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath) ?? _directory);
        File.WriteAllText(CachePath, content);
        _store.Respond = _ => throw new HttpRequestException("offline");

        Assert.Null(Open().GetName(400));
    }

    [Fact]
    public async Task FetchAsync_WhenTheCacheCannotBeWritten_StillAnswersFromMemory()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, "data"), string.Empty);
        GameNameResolver resolver = Open();

        await resolver.FetchAsync(400);

        Assert.Equal("Portal", resolver.GetName(400));
    }

    private GameNameResolver Open() => new(CachePath, _store.CreateClient(string.Empty), _clock, Logger.None);
}
