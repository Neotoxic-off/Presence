using Presence.Accounts;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>Shape of each profile's windows, the chained resume time and the per-account phase.</summary>
public sealed class BehaviorScheduleProfileTests
{
    private static readonly DateTime Thursday = new(2026, 3, 12);
    private static readonly DateTime Saturday = new(2026, 3, 14);

    private static AccountRecord Account(BehaviorProfile profile, double humanizeHours = 0, string username = "farmer_one") =>
        new() { Username = username, Profile = profile, HumanizeHoursPerDay = humanizeHours };

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void WindowsFor_CustomWithoutPositiveHours_HasNoWindow(double hours)
    {
        Assert.Empty(BehaviorSchedule.WindowsFor(Account(BehaviorProfile.Custom, hours), Thursday));
    }

    [Theory]
    [InlineData(8, 6, 1)]
    [InlineData(20, 15, 2.5)]
    [InlineData(30, 15, 2.5)]
    public void WindowsFor_CustomWithHours_SplitsSleepAndTwoHalfBreaksCappedAtTwentyHours(
        double hours, double sleep, double halfBreak)
    {
        var windows = BehaviorSchedule.WindowsFor(Account(BehaviorProfile.Custom, hours), Thursday).ToList();

        Assert.Equal([sleep, halfBreak, halfBreak], windows.Select(window => window.Duration));
        Assert.InRange(windows[0].Start, 21, 26);
        Assert.InRange(windows[1].Start, 9, 15);
        Assert.InRange(windows[2].Start, 16, 21);
    }

    [Theory]
    [MemberData(nameof(HumanDays))]
    public void WindowsFor_Human_HasWorkOnWeekdaysAndOutingsOnWeekends(DateTime day, int expectedWindows)
    {
        Assert.Equal(expectedWindows, BehaviorSchedule.WindowsFor(Account(BehaviorProfile.Human), day).Count());
    }

    public static TheoryData<DateTime, int> HumanDays() => new()
    {
        { Thursday, 3 },
        { Saturday, 4 },
        { Saturday.AddDays(1), 4 },
    };

    [Fact]
    public void WindowsFor_SharedOnARareDay_AddsOneLongGap()
    {
        var windows = BehaviorSchedule.WindowsFor(
            Account(BehaviorProfile.Shared, username: "user5"), new DateTime(2026, 3, 1)).ToList();

        Assert.Contains(windows, window => window.Duration >= 1.5);
    }

    [Fact]
    public void ScheduledBreakEndUtc_WhenAnotherWindowStartsBeforeTheEnd_ChainsToItsEnd()
    {
        AccountRecord account = Account(BehaviorProfile.Shared, username: "user4");
        DateTimeOffset now = new(2026, 3, 12, 3, 5, 0, TimeSpan.Zero);

        DateTimeOffset? end = BehaviorSchedule.BreakEndUtc(account, now);
        DateTimeOffset? chained = BehaviorSchedule.ScheduledBreakEndUtc(account, now);

        Assert.NotNull(end);
        Assert.True(chained > end);
    }

    [Fact]
    public void ScheduledBreakEndUtc_OutsideAnyWindow_IsNull()
    {
        Assert.Null(BehaviorSchedule.ScheduledBreakEndUtc(Account(BehaviorProfile.Custom), new DateTimeOffset(Thursday, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData("", 0.017)]
    [InlineData("Farmer_One", 0.165)]
    [InlineData("farmer_one", 0.165)]
    // hashes to int.MinValue, where Math.Abs(int) overflows
    [InlineData("2wqcadnc", 0.648)]
    public void AccountPhase_IsStableCaseInsensitiveAndInRange(string username, double expected)
    {
        Assert.Equal(expected, BehaviorSchedule.AccountPhase(username), precision: 3);
    }

    [Fact]
    public void IsInBreak_ForAUsernameHashingToIntMinValue_DoesNotThrow()
    {
        AccountRecord account = Account(BehaviorProfile.Human, username: "2wqcadnc");

        Exception? thrown = Record.Exception(
            () => BehaviorSchedule.IsInBreak(account, new DateTimeOffset(Thursday, TimeSpan.Zero).AddHours(12)));

        Assert.Null(thrown);
    }
}
