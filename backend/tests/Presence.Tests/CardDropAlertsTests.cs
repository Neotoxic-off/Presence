using System.Globalization;
using Presence.Steam;
using Presence.Steam.Activity;
using Xunit;

namespace Presence.Tests;

public sealed class CardDropAlertsTests
{
    private readonly List<TimeSpan> _waits = [];
    private readonly List<IReadOnlyList<uint>> _flushed = [];
    private TaskCompletionSource _window = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CardDropAlerts NewAlerts() => new(
        wait =>
        {
            _waits.Add(wait);
            return _window.Task;
        },
        _flushed.Add);

    private static CardDropGame Game(uint appId, int drops) => new(appId, drops, 1);

    /// <summary>"440:3 570:2" = app 440 with 3 drops left, app 570 with 2; "-" = the read failed.</summary>
    private static List<CardDropGame>? Games(string spec) =>
        spec == "-" ? null : [.. spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(game =>
            Game(uint.Parse(game.Split(':')[0], CultureInfo.InvariantCulture), int.Parse(game.Split(':')[1], CultureInfo.InvariantCulture)))];

    [Theory]
    [InlineData("440:3 570:2", "440:2 570:2", new uint[] { 440 })]
    [InlineData("440:1 570:2", "570:2", new uint[] { 440 })]
    [InlineData("440:3", "440:3", new uint[0])]
    [InlineData("440:3", "440:4", new uint[0])]
    [InlineData("440:3", "-", new uint[0])]
    [InlineData("", "440:3", new uint[0])]
    public void Dropped_BeforeAndAfterARead_GivesTheGamesThatLostDrops(string before, string after, uint[] dropped)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        Assert.Equal(dropped, CardDropAlerts.Dropped(Games(before) ?? [], Games(after)));
    }

    [Fact]
    public void Describe_OneGame_SaysCardDropped()
    {
        (string title, string description, IReadOnlyList<(string Name, string Value)> fields) =
            CardDropAlerts.Describe(["Portal 2"], dropsLeft: 4);

        Assert.Equal("Card dropped", title);
        Assert.Equal("A trading card dropped while farming.", description);
        Assert.Equal([("Game", "Portal 2"), ("Drops left", "4")], fields);
    }

    [Fact]
    public void Describe_ManyGames_ListsTenAndCountsTheRest()
    {
        (string title, _, IReadOnlyList<(string Name, string Value)> fields) =
            CardDropAlerts.Describe([.. Enumerable.Range(1, 12).Select(number => $"Game {number}")], dropsLeft: 0);

        Assert.Equal("Cards dropped", title);
        Assert.Equal("Games", fields[0].Name);
        Assert.EndsWith("Game 10\n+2 more", fields[0].Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Add_DropsWithinAWindow_FlushOnceWithEveryGame()
    {
        CardDropAlerts alerts = NewAlerts();

        Task flush = alerts.Add([440]);
        Task merged = alerts.Add([570, 440]);
        Assert.Empty(_flushed);
        _window.SetResult();
        await flush;

        Assert.True(merged.IsCompleted);
        Assert.Equal([CardDropAlerts.Window], _waits);
        Assert.Equal([440u, 570u], Assert.Single(_flushed));
    }

    [Fact]
    public async Task Add_AfterAFlush_OpensANewWindow()
    {
        CardDropAlerts alerts = NewAlerts();
        _window.SetResult();
        await alerts.Add([440]);
        _window = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _window.SetResult();

        await alerts.Add([570]);

        Assert.Equal([[440u], [570u]], _flushed);
    }

    [Fact]
    public async Task Add_NoGame_SchedulesNothing()
    {
        await NewAlerts().Add([]);

        Assert.Empty(_waits);
        Assert.Empty(_flushed);
    }
}
