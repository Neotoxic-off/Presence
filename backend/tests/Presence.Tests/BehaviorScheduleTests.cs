using Presence.Accounts;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The schedule decides when an account goes quiet. It has to be stable across
/// restarts (same account + same day = same windows), it has to cover midnight
/// properly, and 0 h of humanization has to mean 24/7.
/// </summary>
public class BehaviorScheduleTests
{
    private static AccountRecord Account(
        BehaviorProfile profile = BehaviorProfile.Custom,
        double humanizeHours = 0,
        string username = "farmer_one") =>
        new()
        {
            Username = username,
            Profile = profile,
            HumanizeHoursPerDay = humanizeHours,
        };

    [Fact]
    public void Custom_profile_without_hours_never_pauses()
    {
        AccountRecord account = Account();

        for (int hour = 0; hour < 24; hour++)
        {
            DateTimeOffset now = new(2026, 3, 12, hour, 30, 0, TimeSpan.Zero);
            Assert.False(BehaviorSchedule.IsInBreak(account, now));
        }
    }

    [Fact]
    public void Windows_are_stable_for_the_same_account_and_day()
    {
        AccountRecord account = Account(BehaviorProfile.Human);
        DateTime day = new(2026, 3, 12);

        var first = BehaviorSchedule.WindowsFor(account, day).ToList();
        var second = BehaviorSchedule.WindowsFor(account, day).ToList();

        Assert.Equal(first, second);
    }

    [Fact]
    public void Different_accounts_do_not_move_in_lockstep()
    {
        DateTime day = new(2026, 3, 12);

        IEnumerable<(double Start, double Duration)> one = BehaviorSchedule.WindowsFor(Account(BehaviorProfile.Human, username: "alpha"), day);
        IEnumerable<(double Start, double Duration)> two = BehaviorSchedule.WindowsFor(Account(BehaviorProfile.Human, username: "bravo"), day);

        Assert.NotEqual(one.ToList(), two.ToList());
    }

    [Fact]
    public void A_window_starting_before_midnight_still_pauses_after_it()
    {
        // The nerd profile goes to bed past midnight (expressed as >24 h), so
        // the break has to be found from the previous day's windows.
        AccountRecord account = Account(BehaviorProfile.Nerd);
        DateTime day = new(2026, 3, 12);

        (double start, double duration) = BehaviorSchedule.WindowsFor(account, day).First();
        Assert.True(start > 24, "nerd bedtime should spill past midnight");

        // Half an hour into the sleep window, i.e. early on the 13th.
        DateTimeOffset inBed = new DateTimeOffset(day, TimeSpan.Zero).AddHours(start + 0.5);

        Assert.Equal(13, inBed.Day);
        Assert.True(BehaviorSchedule.IsInBreak(account, inBed));
        Assert.False(BehaviorSchedule.IsInBreak(
            account, new DateTimeOffset(day, TimeSpan.Zero).AddHours(start + duration + 0.5)));
    }

    [Fact]
    public void Break_end_is_the_end_of_the_window_we_are_in()
    {
        AccountRecord account = Account(BehaviorProfile.Human);
        DateTime day = new(2026, 3, 16); // a Monday: work block
        (double start, double duration) = BehaviorSchedule.WindowsFor(account, day).ElementAt(1);

        DateTimeOffset atWork = new DateTimeOffset(day, TimeSpan.Zero).AddHours(start + 0.25);
        DateTimeOffset? end = BehaviorSchedule.BreakEndUtc(account, atWork);

        Assert.NotNull(end);
        Assert.Equal(
            new DateTimeOffset(day, TimeSpan.Zero).AddHours(start + duration),
            end!.Value);
    }

    [Fact]
    public void Scheduled_end_never_goes_backwards()
    {
        AccountRecord account = Account(BehaviorProfile.Nerd);
        DateTime day = new(2026, 3, 12);
        (double start, _) = BehaviorSchedule.WindowsFor(account, day).First();

        DateTimeOffset inBed = new DateTimeOffset(day, TimeSpan.Zero).AddHours(start + 0.5);

        DateTimeOffset? end = BehaviorSchedule.BreakEndUtc(account, inBed);
        DateTimeOffset? chained = BehaviorSchedule.ScheduledBreakEndUtc(account, inBed);

        Assert.NotNull(chained);
        Assert.True(chained >= end);
    }

    [Fact]
    public void Shared_profile_keeps_the_account_online_most_of_the_day()
    {
        AccountRecord account = Account(BehaviorProfile.Shared);
        DateTime day = new(2026, 3, 12);

        double pausedHours = Enumerable.Range(0, 24 * 4)
            .Count(quarter => BehaviorSchedule.IsInBreak(
                account, new DateTimeOffset(day, TimeSpan.Zero).AddMinutes(quarter * 15))) / 4.0;

        Assert.InRange(pausedHours, 0, 6);
    }
}
