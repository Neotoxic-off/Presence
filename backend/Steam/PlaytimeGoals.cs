using Presence.Accounts;
using Presence.Stats;

namespace Presence.Steam;

/// <summary>Per-app playtime goals: an app that reached its own goal is no longer announced.</summary>
internal static class PlaytimeGoals
{
    /// <summary>The title of the goal notification, before the game name; phones get it with the "important" preset.</summary>
    public const string ReachedTitle = "Goal reached";

    /// <summary>True once the app has a goal and the emulated time reached it.</summary>
    public static bool IsReached(AccountRecord account, PlaytimeStatsStore stats, uint appId)
    {
        double goal = account.GoalFor(appId);

        return goal > 0
            && stats.GetSeconds(account.Username, appId) >= (long)(goal * 3600);
    }

    /// <summary>The apps of <paramref name="apps"/> still short of their goal, in order.</summary>
    public static List<uint> StillOpen(AccountRecord account, PlaytimeStatsStore stats, IEnumerable<uint> apps) =>
        apps.Where(appId => !IsReached(account, stats, appId)).ToList();

    /// <summary>The configured apps to announce: the primary then the extras, without blanks, repeats or reached goals.</summary>
    public static List<uint> ConfiguredApps(AccountRecord account, PlaytimeStatsStore stats) =>
        StillOpen(
            account,
            stats,
            new List<uint> { account.AppId }
                .Concat(account.ExtraAppIds)
                .Where(appId => appId > 0)
                .Distinct());
}
