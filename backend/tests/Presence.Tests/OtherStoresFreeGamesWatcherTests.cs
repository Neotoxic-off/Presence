using System.Net;
using Presence.FreeGames;
using Presence.Notifications;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Each giveaway must reach Discord exactly once: when it starts, never again
/// on the next check or after a restart, and a bad answer must not wipe the list.
/// </summary>
public sealed class OtherStoresFreeGamesWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-tests-").FullName;
    private readonly StubClock _clock = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));
    private string _feed = Fixtures.Read("epic-empty.json");

    public static TheoryData<string> BadFeeds =>
        new()
        {
            Fixtures.Read("epic-malformed.json"),
            Fixtures.Read("epic-current.json") + new string(' ', (int)OtherStoresFreeGamesWatcher.MaxResponseBytes),
        };

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Announces_a_running_giveaway_only_once()
    {
        OtherStoresFreeGamesWatcher watcher = CreateWatcher();
        _feed = Fixtures.Read("epic-current.json");

        IReadOnlyList<StoreGiveaway> first = await watcher.RefreshAsync(CancellationToken.None);
        IReadOnlyList<StoreGiveaway> second = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Equal(["Skull and Bones Deluxe Edition"], first.Select(giveaway => giveaway.Title));
        Assert.Empty(second);
    }

    [Fact]
    public async Task Announces_an_upcoming_giveaway_when_it_starts()
    {
        OtherStoresFreeGamesWatcher watcher = CreateWatcher();
        _feed = Fixtures.Read("epic-upcoming.json");

        IReadOnlyList<StoreGiveaway> listed = await watcher.RefreshAsync(CancellationToken.None);
        _clock.Now = new DateTimeOffset(2026, 12, 17, 17, 0, 0, TimeSpan.Zero);
        IReadOnlyList<StoreGiveaway> started = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Empty(listed);
        Assert.Equal(
            ["Mystery Game 2 - Holiday Sale 2026", "Them's Fightin' Herds"],
            started.Select(giveaway => giveaway.Title));
    }

    [Fact]
    public async Task Does_not_announce_cached_giveaways_again_after_a_restart()
    {
        _feed = Fixtures.Read("epic-current.json");
        await CreateWatcher().RefreshAsync(CancellationToken.None);
        OtherStoresFreeGamesWatcher restarted = CreateWatcher();

        await restarted.RunAsync(new CancellationToken(canceled: true));

        Assert.Single(restarted.Current);
        Assert.Empty(await restarted.RefreshAsync(CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(BadFeeds))]
    public async Task Keeps_the_previous_list_when_the_feed_is_unusable(string badFeed)
    {
        OtherStoresFreeGamesWatcher watcher = CreateWatcher();
        _feed = Fixtures.Read("epic-upcoming.json");
        await watcher.RefreshAsync(CancellationToken.None);
        _feed = badFeed;

        IReadOnlyList<StoreGiveaway> announced = await watcher.RefreshAsync(CancellationToken.None);

        Assert.Empty(announced);
        Assert.Equal(2, watcher.Current.Count(giveaway => giveaway.Upcoming));
    }

    private OtherStoresFreeGamesWatcher CreateWatcher() =>
        new(
            new StubHttpClientFactory(() => _feed),
            Path.Combine(_directory, "free-games-other-stores.json"),
            new DiscordNotifier(null, Logger.None),
            _clock,
            Logger.None);

    private sealed class StubClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHttpClientFactory(Func<string> feed) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new StubHandler(feed));
    }

    private sealed class StubHandler(Func<string> feed) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(feed()) });
    }
}
