namespace Presence.Steam.Activity;

/// <summary>
/// Turns new card drops into "Card dropped" notifications: the games whose
/// remaining drops went down, gathered for <see cref="Window"/> so one account
/// sends at most one notification per window.
/// </summary>
internal sealed class CardDropAlerts(Func<TimeSpan, Task> delay, Action<IReadOnlyList<uint>> flush)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private const int MaxListedGames = 10;

    private readonly Lock _gate = new();
    private readonly List<uint> _pending = [];
    private bool _scheduled;

    /// <summary>Games with fewer drops left after the read than before; a game gone from the list dropped its last card.</summary>
    public static IReadOnlyList<uint> Dropped(IReadOnlyList<CardDropGame> before, IReadOnlyList<CardDropGame>? after)
    {
        if (after is null)
        {
            return [];
        }

        var left = after.ToDictionary(game => game.AppId, game => game.DropsRemaining);
        return [.. before
            .Where(game => game.DropsRemaining > left.GetValueOrDefault(game.AppId))
            .Select(game => game.AppId)];
    }

    /// <summary>Title, sentence and fields of the notification for the named games.</summary>
    public static (string Title, string Description, IReadOnlyList<(string Name, string Value)> Fields) Describe(
        IReadOnlyList<string> games,
        int dropsLeft)
    {
        string listed = string.Join("\n", games.Take(MaxListedGames))
            + (games.Count > MaxListedGames ? $"\n+{games.Count - MaxListedGames} more" : string.Empty);

        return (
            games.Count == 1 ? "Card dropped" : "Cards dropped",
            games.Count == 1 ? "A trading card dropped while farming." : "Trading cards dropped while farming.",
            [(games.Count == 1 ? "Game" : "Games", listed), ("Drops left", dropsLeft.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
    }

    /// <summary>Queues the games; the first add of a window schedules the one flush that sends them all.</summary>
    public Task Add(IReadOnlyList<uint> apps)
    {
        lock (_gate)
        {
            _pending.AddRange(apps.Except(_pending));

            if (_scheduled || _pending.Count == 0)
            {
                return Task.CompletedTask;
            }

            _scheduled = true;
        }

        return FlushAfterWindowAsync();
    }

    private async Task FlushAfterWindowAsync()
    {
        await delay(Window).ConfigureAwait(false);
        uint[] games;

        lock (_gate)
        {
            games = [.. _pending];
            _pending.Clear();
            _scheduled = false;
        }

        flush(games);
    }
}
