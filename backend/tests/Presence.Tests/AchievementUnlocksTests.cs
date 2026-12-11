using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>Only what was unlocked since the previous refresh is announced; a restart announces nothing old.</summary>
public sealed class AchievementUnlocksTests
{
    private readonly AchievementUnlocks _unlocks = new();

    private static AchievementInfo Achievement(string apiName, bool unlocked) =>
        new(apiName, apiName.ToUpperInvariant(), null, null, null, Hidden: false, unlocked, null, null);

    private static List<AchievementInfo> Set(int unlockedCount, int total) =>
        Enumerable.Range(0, total).Select(index => Achievement($"a{index}", index < unlockedCount)).ToList();

    [Fact]
    public void Update_FirstRefresh_OnlyRecordsTheBaseline()
    {
        UnlockReport report = _unlocks.Update(Set(2, 3));

        Assert.Empty(report.Fresh);
        Assert.Equal((2, 3), (report.Unlocked, report.Total));
    }

    [Fact]
    public void Update_AfterTheBaseline_ReportsOnlyTheNewUnlocks()
    {
        _unlocks.Update(Set(1, 3));

        UnlockReport report = _unlocks.Update(Set(3, 3));

        Assert.Equal(["a1", "a2"], report.Fresh.Select(achievement => achievement.ApiName));
    }

    [Fact]
    public void Update_AfterAReset_RecordsANewBaseline()
    {
        _unlocks.Update(Set(0, 3));
        _unlocks.Reset();

        Assert.Empty(_unlocks.Update(Set(3, 3)).Fresh);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public void IsBurst_StartsAboveFiveFreshUnlocks(int fresh, bool expected)
    {
        _unlocks.Update(Set(0, 10));

        Assert.Equal(expected, _unlocks.Update(Set(fresh, 10)).IsBurst);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void IsComplete_OnceEveryAchievementIsUnlocked(int unlocked, bool expected)
    {
        Assert.Equal(expected, _unlocks.Update(Set(unlocked, 3)).IsComplete);
    }
}
