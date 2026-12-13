using Presence.Steam.Insights;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>Owned games as last played and two-week playtime, sorted by recent, cached for an hour.</summary>
public sealed class LibraryPlaytimeTests
{
    private readonly ManualClock _clock = new();
    private readonly FakeLiveAccount _alice = new() { OwnedGames = Owned(Game(10, 600, 0, 0), Game(20, 90, 30, 1_765_000_000), Game(30, 1200, 0, 1_764_000_000)) };

    [Fact]
    public void ReportOf_KeepsTheGamesPlayedInTwoWeeks_MostRecentFirst()
    {
        PlaytimeReport report = LibraryPlaytime.ReportOf(Owned(Game(10, 600, 0, 0), Game(20, 90, 30, 1_765_000_000), Game(30, 1200, 0, 1_764_000_000), Game(40, 50, 15, 1_764_500_000), Game(0, 5, 5, 0)), ManualClock.Start);

        Assert.Equal([20u, 40u], report.Games.Select(game => game.AppId));
        Assert.Equal(new PlayedGame(20, "Game 20", 90, 30, DateTimeOffset.FromUnixTimeSeconds(1_765_000_000)), report.Games[0]);
        Assert.Equal(5, report.OwnedCount);
        Assert.Equal(ManualClock.Start, report.ReadAt);
    }

    [Fact]
    public void ReportOf_HugeLibrary_KeepsTheMostRecentGames()
    {
        CPlayer_GetOwnedGames_Response owned = Owned([.. Enumerable.Range(1, LibraryPlaytime.MaxGames + 50).Select(appId => Game(appId, 10, 5, (uint)(1_700_000_000 + appId)))]);

        PlaytimeReport report = LibraryPlaytime.ReportOf(owned, ManualClock.Start);

        Assert.Equal(LibraryPlaytime.MaxGames, report.Games.Count);
        Assert.Equal((uint)(LibraryPlaytime.MaxGames + 50), report.Games[0].AppId);
    }

    [Fact]
    public void ReportOf_NoName_FallsBackToTheAppId()
    {
        CPlayer_GetOwnedGames_Response owned = Owned(new CPlayer_GetOwnedGames_Response.Game { appid = 7, playtime_forever = -1, playtime_2weeks = 1 });

        PlayedGame game = Assert.Single(LibraryPlaytime.ReportOf(owned, ManualClock.Start).Games);

        Assert.Equal(new PlayedGame(7, "App 7", 0, 1, null), game);
    }

    [Fact]
    public async Task Read_WithinAnHour_IsServedFromTheCache()
    {
        LibraryPlaytime playtime = new(_clock);
        await playtime.ReadAsync(_alice);
        _clock.Advance(LibraryPlaytime.MaxAge - TimeSpan.FromMinutes(1));

        await playtime.ReadAsync(_alice);

        Assert.Equal(1, _alice.OwnedGamesReads);
    }

    [Fact]
    public async Task Read_AfterAnHour_AsksSteamAgain()
    {
        LibraryPlaytime playtime = new(_clock);
        await playtime.ReadAsync(_alice);
        _clock.Advance(LibraryPlaytime.MaxAge);

        await playtime.ReadAsync(_alice);

        Assert.Equal(2, _alice.OwnedGamesReads);
    }

    [Fact]
    public async Task Read_SteamSilent_IsNullAndNotCached()
    {
        _alice.OwnedGames = null;
        LibraryPlaytime playtime = new(_clock);

        Assert.Null(await playtime.ReadAsync(_alice));
        Assert.Null(playtime.Cached("alice"));
    }

    [Fact]
    public async Task RecentlyPlayedAppIds_AreTheGamesWithTwoWeekPlaytime()
    {
        LibraryPlaytime playtime = new(_clock);

        await playtime.ReadAsync(_alice);

        Assert.Equal([20u], playtime.RecentlyPlayedAppIds());
    }

    private static CPlayer_GetOwnedGames_Response Owned(params CPlayer_GetOwnedGames_Response.Game[] games)
    {
        CPlayer_GetOwnedGames_Response response = new();
        response.games.AddRange(games);
        return response;
    }

    private static CPlayer_GetOwnedGames_Response.Game Game(int appId, int total, int twoWeeks, uint lastPlayed) => new()
    {
        appid = appId,
        name = appId == 0 ? string.Empty : $"Game {appId}",
        playtime_forever = total,
        playtime_2weeks = twoWeeks,
        rtime_last_played = lastPlayed,
    };
}
