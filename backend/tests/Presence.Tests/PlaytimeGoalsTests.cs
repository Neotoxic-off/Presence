using Presence.Accounts;
using Presence.Stats;
using Presence.Steam;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>An app stops being announced the moment its own goal is met, and never comes back on a restart.</summary>
public sealed class PlaytimeGoalsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-goals-").FullName;
    private readonly PlaytimeStatsStore _stats;

    public PlaytimeGoalsTests()
    {
        _stats = new PlaytimeStatsStore(Path.Combine(_directory, "stats.json"), new ManualClock(), Logger.None);
    }

    public void Dispose()
    {
        _stats.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static AccountRecord Account(double goalHours = 0, params uint[] extraAppIds) =>
        new() { Username = "alice", AppId = 440, GoalHours = goalHours, ExtraAppIds = extraAppIds };

    [Theory]
    [InlineData(0, 999_999, false)]
    [InlineData(1, 3599, false)]
    [InlineData(1, 3600, true)]
    [InlineData(1.5, 5400, true)]
    public void IsReached_ComparesTheEmulatedTimeWithTheGoal(double goalHours, long seconds, bool expected)
    {
        _stats.AddSeconds("alice", 440, seconds);

        Assert.Equal(expected, PlaytimeGoals.IsReached(Account(goalHours), _stats, 440));
    }

    [Fact]
    public void StillOpen_KeepsTheOrderAndDropsReachedApps()
    {
        AccountRecord account = Account() with { GoalHoursByApp = new Dictionary<uint, double> { [570] = 1 } };
        _stats.AddSeconds("alice", 570, 3600);

        Assert.Equal([730u, 440u], PlaytimeGoals.StillOpen(account, _stats, [730, 570, 440]));
    }

    [Fact]
    public void ConfiguredApps_PutsThePrimaryFirstWithoutBlanksRepeatsOrReachedGoals()
    {
        Dictionary<uint, double> goals = new() { [730] = 2 };
        AccountRecord account = Account(0, 0, 570, 440, 730, 570) with { GoalHoursByApp = goals };
        _stats.AddSeconds("alice", 730, 7200);

        Assert.Equal([440u, 570u], PlaytimeGoals.ConfiguredApps(account, _stats));
    }
}
