using Presence.Api;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Goals decide when a worker stops farming, so a goal silently kept (or
/// silently dropped) is the kind of bug nobody notices for weeks.
/// </summary>
public class GoalSanitizerTests
{
    private const uint Primary = 730;
    private static readonly uint[] Extras = [440, 570];

    [Fact]
    public void Drops_goals_on_games_the_account_does_not_announce()
    {
        Dictionary<uint, double> result = GoalSanitizer.Sanitize(
            new Dictionary<uint, double> { [Primary] = 10, [999] = 50 },
            primaryGoalHours: null,
            Primary,
            Extras);

        Assert.Equal(new[] { Primary }, result.Keys);
    }

    [Fact]
    public void Keeps_goals_on_extra_games()
    {
        Dictionary<uint, double> result = GoalSanitizer.Sanitize(
            new Dictionary<uint, double> { [440] = 25 },
            primaryGoalHours: null,
            Primary,
            Extras);

        Assert.Equal(25, result[440]);
    }

    [Fact]
    public void Zero_or_negative_hours_mean_no_goal()
    {
        Dictionary<uint, double> result = GoalSanitizer.Sanitize(
            new Dictionary<uint, double> { [Primary] = 0, [440] = -5 },
            primaryGoalHours: null,
            Primary,
            Extras);

        Assert.Empty(result);
    }

    [Fact]
    public void Legacy_goal_hours_wins_for_the_primary_app()
    {
        Dictionary<uint, double> result = GoalSanitizer.Sanitize(
            new Dictionary<uint, double> { [Primary] = 10 },
            primaryGoalHours: 42,
            Primary,
            Extras);

        Assert.Equal(42, result[Primary]);
    }

    [Fact]
    public void A_record_written_before_per_app_goals_keeps_its_goal()
    {
        Dictionary<uint, double> result = GoalSanitizer.Sanitize(
            goals: null,
            primaryGoalHours: null,
            Primary,
            Extras,
            legacyGoalHours: 12);

        Assert.Equal(12, result[Primary]);
    }

    [Fact]
    public void An_explicit_map_without_the_primary_app_clears_its_goal()
    {
        // The client sent a map on purpose: the legacy field must not resurrect
        // a goal the user just removed.
        Dictionary<uint, double> result = GoalSanitizer.Sanitize(
            new Dictionary<uint, double> { [440] = 5 },
            primaryGoalHours: null,
            Primary,
            Extras,
            legacyGoalHours: null);

        Assert.False(result.ContainsKey(Primary));
    }

    [Fact]
    public void Hours_are_clamped_to_a_sane_ceiling()
    {
        Dictionary<uint, double> result = GoalSanitizer.Sanitize(
            new Dictionary<uint, double> { [Primary] = 1_000_000 },
            primaryGoalHours: null,
            Primary,
            Extras);

        Assert.Equal(100_000, result[Primary]);
    }
}
