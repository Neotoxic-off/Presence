using System.Collections.Concurrent;
using SteamKit2.Internal;

namespace Presence.Steam.Insights;

/// <summary>One owned game's playtime; <paramref name="LastPlayed"/> is null when Steam has none.</summary>
internal sealed record PlayedGame(
    uint AppId,
    string Name,
    long MinutesTotal,
    long MinutesTwoWeeks,
    DateTimeOffset? LastPlayed);

/// <summary>The most recently played games of an account's library, out of <paramref name="OwnedCount"/>.</summary>
internal sealed record PlaytimeReport(IReadOnlyList<PlayedGame> Games, int OwnedCount, DateTimeOffset ReadAt);

/// <summary>
/// Last played and two-week playtime per owned game, from Player.GetOwnedGames
/// (it returns both, so ClientGetLastPlayedTimes is not needed). Each account's
/// read is kept for <see cref="MaxAge"/>, shared by the API and the news watcher.
/// </summary>
internal sealed class LibraryPlaytime(TimeProvider clock)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);

    /// <summary>shortcut: a library is cut to its 200 most recently played games; page it if the UI needs more.</summary>
    public const int MaxGames = 200;

    private readonly ConcurrentDictionary<string, PlaytimeReport> _reports = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The account's last read, null when there is none yet.</summary>
    public PlaytimeReport? Cached(string username) => _reports.GetValueOrDefault(username);

    /// <summary>The cached read while fresh, else a new one; null when Steam did not answer.</summary>
    public async Task<PlaytimeReport?> ReadAsync(ILiveAccount account)
    {
        DateTimeOffset now = clock.GetUtcNow();

        if (_reports.TryGetValue(account.Username, out PlaytimeReport? cached) && now - cached.ReadAt < MaxAge)
        {
            return cached;
        }

        if (await account.GetOwnedGamesAsync().ConfigureAwait(false) is not { } owned)
        {
            return null;
        }

        PlaytimeReport report = ReportOf(owned, now);
        _reports[account.Username] = report;
        return report;
    }

    /// <summary>Apps any account played in the last two weeks, from the reads kept.</summary>
    public IReadOnlySet<uint> RecentlyPlayedAppIds() =>
        _reports.Values
            .SelectMany(report => report.Games)
            .Where(game => game.MinutesTwoWeeks > 0)
            .Select(game => game.AppId)
            .ToHashSet();

    /// <summary>The games played in the last two weeks, most recently played first, then most played.</summary>
    public static PlaytimeReport ReportOf(CPlayer_GetOwnedGames_Response owned, DateTimeOffset now) => new(
        [.. owned.games
            .Where(game => game.appid > 0 && game.playtime_2weeks > 0)
            .Select(GameOf)
            .OrderByDescending(game => game.LastPlayed ?? DateTimeOffset.MinValue)
            .ThenByDescending(game => game.MinutesTotal)
            .Take(MaxGames)],
        owned.games.Count,
        now);

    private static PlayedGame GameOf(CPlayer_GetOwnedGames_Response.Game game) => new(
        (uint)game.appid,
        string.IsNullOrWhiteSpace(game.name) ? $"App {game.appid}" : game.name,
        Math.Max(game.playtime_forever, 0),
        Math.Max(game.playtime_2weeks, 0),
        game.rtime_last_played == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(game.rtime_last_played));
}
