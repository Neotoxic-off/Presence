using Presence.Accounts;

namespace Presence.Steam;

/// <summary>
/// When an account is supposed to be away from the keyboard. Windows are pure
/// functions of the account name and the day, so they are stable across
/// restarts, never in lockstep between accounts, and testable on their own.
/// All times are UTC hours since midnight; a window starting past 24 h spills
/// into the next day (a nerd going to bed at 01:30).
/// </summary>
internal static class BehaviorSchedule
{
    /// <summary>True while the account should be showing as away.</summary>
    public static bool IsInBreak(AccountRecord account, DateTimeOffset nowUtc) =>
        BreakEndUtc(account, nowUtc) is not null;

    /// <summary>
    /// End of the window containing <paramref name="nowUtc"/>, or null when no
    /// window is active.
    /// </summary>
    public static DateTimeOffset? BreakEndUtc(AccountRecord account, DateTimeOffset nowUtc)
    {
        DateTime day = nowUtc.UtcDateTime.Date;
        double hoursNow = (nowUtc.UtcDateTime - day).TotalHours;

        foreach ((double start, double duration) in WindowsFor(account, day))
        {
            if (InWindow(hoursNow, start, duration))
            {
                return WindowEnd(day, start, duration);
            }
        }

        // Yesterday's windows can spill past midnight into today.
        foreach ((double start, double duration) in WindowsFor(account, day.AddDays(-1)))
        {
            if (InWindow(hoursNow + 24, start, duration))
            {
                return WindowEnd(day.AddDays(-1), start, duration);
            }
        }

        return null;
    }

    /// <summary>Hours <paramref name="account"/> shows in-game on <paramref name="day"/> (UTC), yesterday's spill included.</summary>
    public static double InGameHours(AccountRecord account, DateTime day) =>
        InGameHours(WindowsFor(account, day), WindowsFor(account, day.AddDays(-1)));

    /// <summary>Same as <see cref="InGameHours(AccountRecord, DateTime)"/> as if the account ran <paramref name="profile"/>.</summary>
    public static double InGameHours(AccountRecord account, BehaviorProfile profile, DateTime day) =>
        InGameHours(account with { Profile = profile }, day);

    /// <summary>
    /// 24 h minus the union of the breaks inside one day: <paramref name="today"/>'s
    /// windows plus <paramref name="yesterday"/>'s shifted back 24 h, clipped to
    /// [0, 24) and counted once where they overlap.
    /// </summary>
    public static double InGameHours(
        IEnumerable<(double Start, double Duration)> today,
        IEnumerable<(double Start, double Duration)> yesterday)
    {
        IEnumerable<(double Start, double End)> breaks = today
            .Concat(yesterday.Select(window => (Start: window.Start - 24, window.Duration)))
            .Select(window => (Start: Math.Max(window.Start, 0), End: Math.Min(window.Start + window.Duration, 24)))
            .Where(window => window.End > window.Start)
            .OrderBy(window => window.Start);
        double away = 0;
        double coveredUntil = 0;

        foreach ((double start, double end) in breaks)
        {
            if (end > coveredUntil)
            {
                away += end - Math.Max(start, coveredUntil);
                coveredUntil = end;
            }
        }

        return 24 - away;
    }

    public static IEnumerable<(double Start, double Duration)> WindowsFor(
        AccountRecord account,
        DateTime day) =>
        account.Profile switch
        {
            BehaviorProfile.Human => HumanWindows(account, day),
            BehaviorProfile.Nerd => NerdWindows(account, day),
            BehaviorProfile.Shared => SharedWindows(account, day),
            _ => CustomWindows(account, day),
        };

    /// <summary>Legacy schedule: HumanizeHoursPerDay = sleep (75 %) + two half-breaks.</summary>
    private static IEnumerable<(double Start, double Duration)> CustomWindows(
        AccountRecord account,
        DateTime day)
    {
        double totalHours = Math.Min(account.HumanizeHoursPerDay, 20);

        if (totalHours <= 0)
        {
            yield break;
        }

        double sleepHours = totalHours * 0.75;
        double breakHours = totalHours - sleepHours;

        yield return (SleepStartFor(account, day), sleepHours);

        // breakHours is a quarter of a positive total, so always positive here.
        double phase = AccountPhase(account.Username);
        Random breakRandom = new(DailySeed(account.Username, day) ^ 0x5EED);
        double firstBreak = 9 + phase * 3 + breakRandom.NextDouble() * 3;   // ~09:00-15:00
        double secondBreak = 16 + phase * 2 + breakRandom.NextDouble() * 3; // ~16:00-21:00
        double half = breakHours / 2;

        yield return (firstBreak, half);
        yield return (secondBreak, half);
    }

    /// <summary>
    /// Normal person: ~8 h sleep, a work/school block on weekdays plus dinner,
    /// longer outings on weekends. Plays ~4-7 h/day, more on weekends.
    /// </summary>
    private static IEnumerable<(double Start, double Duration)> HumanWindows(
        AccountRecord account,
        DateTime day)
    {
        Random daily = new(DailySeed(account.Username, day) ^ 0x48AB);
        double phase = AccountPhase(account.Username);

        // Bedtime 22:30-00:30 per account, 7.5-8.5 h of sleep.
        double bedtime = 22.5 + phase * 2 + (daily.NextDouble() - 0.5);
        yield return (bedtime, 7.5 + daily.NextDouble());

        bool weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

        if (!weekend)
        {
            // Work/school ~08:15-17:30, then dinner.
            double workStart = 8.25 + phase * 1.5 + (daily.NextDouble() - 0.5) * 0.5;
            yield return (workStart, 8.5 + daily.NextDouble());
            yield return (19 + daily.NextDouble(), 0.5 + daily.NextDouble() * 0.5);
        }
        else
        {
            // Two daytime outings + dinner.
            yield return (10 + daily.NextDouble() * 2, 1.5 + daily.NextDouble() * 1.5);
            yield return (15 + daily.NextDouble() * 2, 1 + daily.NextDouble() * 2);
            yield return (19.5 + daily.NextDouble(), 0.5 + daily.NextDouble() * 0.5);
        }
    }

    /// <summary>
    /// Heavy gamer: sleeps late (01:30-03:30) and short (6-7.5 h), only meal
    /// breaks during the day. Guarantees well over 8 h in-game (~15 h typical).
    /// </summary>
    private static IEnumerable<(double Start, double Duration)> NerdWindows(
        AccountRecord account,
        DateTime day)
    {
        Random daily = new(DailySeed(account.Username, day) ^ 0x4E5D);
        double phase = AccountPhase(account.Username);

        // Bedtime past midnight: expressed as >24 h so it spills into the next day.
        double bedtime = 25.5 + phase * 2 + (daily.NextDouble() - 0.5);
        yield return (bedtime, 6 + daily.NextDouble() * 1.5);

        // Lunch + dinner, occasionally a third short break.
        yield return (12.5 + daily.NextDouble() * 1.5, 0.4 + daily.NextDouble() * 0.35);
        yield return (19 + daily.NextDouble() * 1.5, 0.5 + daily.NextDouble() * 0.5);

        if (daily.NextDouble() < 0.5)
        {
            yield return (16 + daily.NextDouble() * 2, 0.25 + daily.NextDouble() * 0.25);
        }
    }

    /// <summary>
    /// Shared account (several people trading off): no sleep window, just 3-6
    /// short scattered gaps, rarely a longer one. ~21-23 h/day in-game.
    /// </summary>
    private static IEnumerable<(double Start, double Duration)> SharedWindows(
        AccountRecord account,
        DateTime day)
    {
        Random daily = new(DailySeed(account.Username, day) ^ 0x54A2);
        int gaps = 3 + daily.Next(4);

        for (int i = 0; i < gaps; i++)
        {
            yield return (daily.NextDouble() * 24, 0.25 + daily.NextDouble() * 0.75);
        }

        if (daily.NextDouble() < 0.15)
        {
            yield return (daily.NextDouble() * 24, 1.5 + daily.NextDouble() * 1.5);
        }
    }

    private static DateTimeOffset WindowEnd(DateTime day, double startHours, double durationHours) =>
        new DateTimeOffset(day, TimeSpan.Zero).AddHours(startHours + durationHours);

    private static bool InWindow(double nowHours, double startHours, double durationHours) =>
        nowHours >= startHours && nowHours < startHours + durationHours;

    /// <summary>Stable 0..1 "personality" per account, so accounts never move in lockstep.</summary>
    public static double AccountPhase(string username)
    {
        int hash = 17;

        foreach (char character in username.ToLowerInvariant())
        {
            hash = unchecked(hash * 31 + character);
        }

        // long: Math.Abs(int.MinValue) overflows, and some usernames hash to it.
        return (Math.Abs((long)hash) % 1000) / 1000.0;
    }

    /// <summary>Per-account bedtime (21:30–01:30) plus ±30 min of daily jitter.</summary>
    private static double SleepStartFor(AccountRecord account, DateTime day)
    {
        double baseBedtime = 21.5 + AccountPhase(account.Username) * 4.0;
        Random daily = new(DailySeed(account.Username, day));
        return baseBedtime + (daily.NextDouble() - 0.5);
    }

    private static int DailySeed(string username, DateTime day)
    {
        int seed = day.Year * 1000 + day.DayOfYear;

        foreach (char character in username.ToLowerInvariant())
        {
            seed = unchecked(seed * 31 + character);
        }

        return seed;
    }
}
