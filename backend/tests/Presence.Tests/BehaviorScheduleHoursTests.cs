using Presence.Accounts;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>In-game hours of one local day: its length minus the union of its breaks, and each profile's documented range.</summary>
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
        IEnumerable<(double Start, double Duration)> breaks =
            Windows(today).Concat(Windows(yesterday).Select(window => (window.Start - 24, window.Duration)));

        Assert.Equal(expected, BehaviorSchedule.InGameHours(breaks, 24), 6);
    }

    [Fact]
    public void InGameHours_CustomWithoutHours_IsTheWholeDay()
    {
        Assert.Equal(24, BehaviorSchedule.InGameHours(Account(), BehaviorProfile.Custom, Thursday, TimeZoneInfo.Utc));
    }

    [Fact]
    public void InGameHours_CustomOverTwentyHours_IsCappedLikeTwenty()
    {
        Assert.All(FourWeeks, day => Assert.Equal(
            BehaviorSchedule.InGameHours(Account(humanizeHours: 20), BehaviorProfile.Custom, day, TimeZoneInfo.Utc),
            BehaviorSchedule.InGameHours(Account(humanizeHours: 30), BehaviorProfile.Custom, day, TimeZoneInfo.Utc)));
    }

    [Fact]
    public void InGameHours_WithAProfile_IgnoresTheAccountsOwnProfile()
    {
        AccountRecord nerd = Account() with { Profile = BehaviorProfile.Nerd };

        Assert.Equal(
            BehaviorSchedule.InGameHours(nerd, Thursday, TimeZoneInfo.Utc),
            BehaviorSchedule.InGameHours(Account(), BehaviorProfile.Nerd, Thursday, TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData("farmer_one")]
    [InlineData("user5")]
    [InlineData("alice")]
    public void InGameHours_Human_FourToSevenOnWeekdaysAndMoreOnWeekends(string username)
    {
        ILookup<bool, double> byWeekend = FourWeeks.ToLookup(
            day => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
            day => BehaviorSchedule.InGameHours(Account(username), BehaviorProfile.Human, day, TimeZoneInfo.Utc));

        Assert.InRange(byWeekend[false].Average(), 4, 7);
        Assert.True(byWeekend[true].Min() > byWeekend[false].Max());
    }

    [Theory]
    [InlineData("farmer_one")]
    [InlineData("user5")]
    [InlineData("alice")]
    public void InGameHours_Nerd_OverEightHoursEveryDayAndAboutFifteen(string username)
    {
        List<double> hours = [.. FourWeeks.Select(day => BehaviorSchedule.InGameHours(Account(username), BehaviorProfile.Nerd, day, TimeZoneInfo.Utc))];

        Assert.True(hours.Min() > 8);
        Assert.InRange(hours.Average(), 14, 17);
    }

    [Theory]
    [InlineData("farmer_one")]
    [InlineData("user5")]
    [InlineData("alice")]
    public void InGameHours_Shared_AboutTwentyOneToTwentyThree(string username)
    {
        double average = FourWeeks.Average(day => BehaviorSchedule.InGameHours(Account(username), BehaviorProfile.Shared, day, TimeZoneInfo.Utc));

        Assert.InRange(average, 20, 23);
    }

    [Theory]
    [InlineData(29, 23)]
    [InlineData(30, 24)]
    public void InGameHours_OnAParisSpringDstDay_CountsTheLocalDaysHours(int day, double expected)
    {
        Assert.Equal(expected, BehaviorSchedule.InGameHours(Account(), BehaviorProfile.Custom, new DateTime(2026, 3, day), Paris), 6);
    }

    [Fact]
    public void InGameHours_OnTheParisAutumnDstDay_CountsTwentyFiveHours()
    {
        Assert.Equal(25, BehaviorSchedule.InGameHours(Account(), BehaviorProfile.Custom, new DateTime(2026, 10, 25), Paris), 6);
    }

    [Fact]
    public void InGameHours_InTokyo_CountsTheUtcBreaksThatFallInsideTheLocalDay()
    {
        AccountRecord nerd = Account() with { Profile = BehaviorProfile.Nerd };
        // Tokyo's Thursday is UTC Wednesday 15:00 to Thursday 15:00, so Tuesday's late bedtime can still spill into it.
        IEnumerable<(double Start, double Duration)> breaks = new[] { (Day: -2, Shift: -39), (Day: -1, Shift: -15), (Day: 0, Shift: 9) }
            .SelectMany(utc => BehaviorSchedule.WindowsFor(nerd, Thursday.AddDays(utc.Day))
                .Select(window => (window.Start + utc.Shift, window.Duration)));

        double tokyo = BehaviorSchedule.InGameHours(nerd, Thursday, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"));

        Assert.Equal(BehaviorSchedule.InGameHours(breaks, 24), tokyo, 6);
        Assert.NotEqual(BehaviorSchedule.InGameHours(nerd, Thursday, TimeZoneInfo.Utc), tokyo, 6);
    }

    private static TimeZoneInfo Paris => TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    private static IEnumerable<(double Start, double Duration)> Windows(double[] flat) =>
        flat.Chunk(2).Select(pair => (pair[0], pair[1]));
}
