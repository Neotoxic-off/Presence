using System.Net;
using Presence.FreeGames;
using Presence.Notifications;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The hourly loop, and a cache that is missing, corrupt or not writable.</summary>
public sealed class OtherStoresFreeGamesWatcherRunTests : IDisposable
{
    private static readonly TimeSpan Hourly = TimeSpan.FromHours(1);

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-other-").FullName;
    private readonly InstantClock _clock = new() { Now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero) };
    private readonly StubHttp _http = new();

    public OtherStoresFreeGamesWatcherRunTests() =>
        _http.Respond = Routes.By(("freeGamesPromotions", Routes.Json(Fixtures.Read("epic-current.json"))));

    private string CachePath => Path.Combine(_directory, "free-games-other-stores.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task RunAsync_ChecksTheFeedEveryHourUntilStopped()
    {
        OtherStoresFreeGamesWatcher watcher = CreateWatcher();
        using CancellationTokenSource stop = new();
        _clock.StopAt(Hourly, 2, stop);

        await watcher.RunAsync(stop.Token);

        Assert.Equal(2, Routes.Count(_http, "freeGamesPromotions"));
        Assert.Equal([Hourly, Hourly], _clock.Waits);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    public async Task RunAsync_WithACorruptCache_StartsEmptyAndRefetches(string cache)
    {
        await File.WriteAllTextAsync(CachePath, cache);
        _http.Respond = Routes.By(("freeGamesPromotions", Routes.Status(HttpStatusCode.ServiceUnavailable)));
        OtherStoresFreeGamesWatcher watcher = CreateWatcher();

        await RunOnceAsync(watcher);

        Assert.Empty(watcher.Current);
    }

    [Fact]
    public async Task RefreshAsync_WhenTheCacheIsAFolder_StillAnnounces()
    {
        Directory.CreateDirectory(CachePath);
        OtherStoresFreeGamesWatcher watcher = CreateWatcher();

        IReadOnlyList<StoreGiveaway> announced = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Single(announced);
    }

    [Fact]
    public async Task RefreshAsync_WhenTheCacheFolderCannotBeCreated_StillAnnounces()
    {
        string blocker = Path.Combine(_directory, "blocker");
        await File.WriteAllTextAsync(blocker, "a file where a folder should be");
        OtherStoresFreeGamesWatcher watcher = new(
            _http,
            Path.Combine(blocker, "cache.json"),
            new DiscordNotifier(null, Logger.None),
            _clock,
            Logger.None);

        IReadOnlyList<StoreGiveaway> announced = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Single(announced);
    }

    private async Task RunOnceAsync(OtherStoresFreeGamesWatcher watcher)
    {
        using CancellationTokenSource stop = new();
        _clock.StopAt(Hourly, 1, stop);
        await watcher.RunAsync(stop.Token);
    }

    private OtherStoresFreeGamesWatcher CreateWatcher() =>
        new(_http, CachePath, new DiscordNotifier(null, Logger.None), _clock, Logger.None);
}
