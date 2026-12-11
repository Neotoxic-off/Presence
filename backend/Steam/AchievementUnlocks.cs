namespace Presence.Steam;

/// <summary>Achievements unlocked since the previous refresh, and the totals after it.</summary>
internal sealed record UnlockReport(IReadOnlyList<AchievementInfo> Fresh, int Unlocked, int Total)
{
    private const int BurstSize = 5;

    /// <summary>
    /// A burst this large is the game re-reporting its whole set (schema or
    /// ownership hiccup) rather than real play: one line instead of a flood.
    /// </summary>
    public bool IsBurst => Fresh.Count > BurstSize;

    public bool IsComplete => Unlocked == Total;
}

/// <summary>
/// Tracks which achievements were already unlocked. The first refresh only
/// records the baseline — otherwise every achievement already earned would be
/// announced on each restart.
/// </summary>
internal sealed class AchievementUnlocks
{
    private HashSet<string>? _baseline;

    public UnlockReport Update(IReadOnlyList<AchievementInfo> achievements)
    {
        var unlocked = achievements
            .Where(achievement => achievement.Unlocked)
            .Select(achievement => achievement.ApiName)
            .ToHashSet(StringComparer.Ordinal);

        HashSet<string>? baseline = _baseline;
        _baseline = unlocked;

        List<AchievementInfo> fresh = baseline is null
            ? []
            : achievements
                .Where(achievement => achievement.Unlocked && !baseline.Contains(achievement.ApiName))
                .ToList();

        return new UnlockReport(fresh, unlocked.Count, achievements.Count);
    }

    /// <summary>Forgets the baseline, for a switch to another game.</summary>
    public void Reset() => _baseline = null;
}
