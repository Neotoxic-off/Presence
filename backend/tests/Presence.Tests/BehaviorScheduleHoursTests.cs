using Presence.Accounts;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>In-game hours of one day: 24 h minus the union of its breaks, and each profile's documented range.</summary>
public sealed class BehaviorScheduleHoursTests
{
    private static readonly DateTime Thursday = new(2026, 3, 12);

    private static readonly IEnumerable<DateTime> FourWeeks =
        Enumerable.Range(0, 28).Select(offset => new DateTime(2026, 3, 2).AddDays(offset));

    private static AccountRecord Account(string username = "farmer_one", double humanizeHours = 0) =>
        new() { Username = username, HumanizeHoursPerDay = humanizeHours };

    /// <summary>Windows are (start, duration) pairs flattened, since attributes cannot hold tuples.</summary>
    [Theory]
    [InlineData(new double[] { }, new double[] { }, 24)]
    [InlineData(new double[] { 10, 2, 11, 2 }, new double[] { }, 21)]
    [InlineData(new double[] { 10, 4, 11, 1 }, new double[] { }, 20)]
    [InlineData(new double[] { 23, 3 }, new double[] { }, 23)]
    [InlineData(new double[] { 25.5, 6 }, new double[] { }, 24)]
    [InlineData(new double[] { }, new double[] { 23, 3 }, 22)]
    [InlineData(new double[] { 1, 2 }, new double[] { 23, 3 }, 21)]
    public void InGameHours_CountsEachBreakHourOnceInsideTheDay(double[] today, double[] yesterday, double expected)
    {
        Assert.Equal(expected, BehaviorSchedule.InGameHours(Windows(today), Windows(yesterday)), 6);
    }

    [Fact]
    public void InGameHours_CustomWithoutHours_IsTheWholeDay()
    {
        Assert.Equal(24, BehaviorSchedule.InGameHours(Account(), BehaviorProfile.Custom, Thursday));
    }

    [Fact]
    public void InGameHours_CustomOverTwentyHours_IsCappedLikeTwenty()
    {
        Assert.All(FourWeeks, day => Assert.Equal(
            BehaviorSchedule.InGameHours(Account(humanizeHours: 20), BehaviorProfile.Custom, day),
            BehaviorSchedule.InGameHours(Account(humanizeHours: 30), BehaviorProfile.Custom, day)));
    }

    [Fact]
    public void InGameHours_WithAProfile_IgnoresTheAccountsOwnProfile()
    {
        AccountRecord nerd = Account() with { Profile = BehaviorProfile.Nerd };

        Assert.Equal(
            BehaviorSchedule.InGameHours(nerd, Thursday),
            BehaviorSchedule.InGameHours(Account(), BehaviorProfile.Nerd, Thursday));
    }

    [Theory]
    [InlineData("farmer_one")]
    [InlineData("user5")]
    [InlineData("alice")]
    public void InGameHours_Human_FourToSevenOnWeekdaysAndMoreOnWeekends(string username)
    {
        ILookup<bool, double> byWeekend = FourWeeks.ToLookup(
            day => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
            day => BehaviorSchedule.InGameHours(Account(username), BehaviorProfile.Human, day));

        Assert.InRange(byWeekend[false].Average(), 4, 7);
        Assert.True(byWeekend[true].Min() > byWeekend[false].Max());
    }

    [Theory]
    [InlineData("farmer_one")]
    [InlineData("user5")]
    [InlineData("alice")]
    public void InGameHours_Nerd_OverEightHoursEveryDayAndAboutFifteen(string username)
    {
        List<double> hours = [.. FourWeeks.Select(day => BehaviorSchedule.InGameHours(Account(username), BehaviorProfile.Nerd, day))];

        Assert.True(hours.Min() > 8);
        Assert.InRange(hours.Average(), 14, 17);
    }

    [Theory]
    [InlineData("farmer_one")]
    [InlineData("user5")]
    [InlineData("alice")]
    public void InGameHours_Shared_AboutTwentyOneToTwentyThree(string username)
    {
        double average = FourWeeks.Average(day => BehaviorSchedule.InGameHours(Account(username), BehaviorProfile.Shared, day));

        Assert.InRange(average, 20, 23);
    }

    private static IEnumerable<(double Start, double Duration)> Windows(double[] flat) =>
        flat.Chunk(2).Select(pair => (pair[0], pair[1]));
}
