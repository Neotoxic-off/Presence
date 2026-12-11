using System.Globalization;
using Presence.Steam;
using SteamKit2;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The schema parser reads a binary KeyValues blob whose exact shape varies by
/// game; these build the blob the way Steam does and pin the behaviour the UI
/// depends on (names, unlock state, counters).
/// </summary>
public class AchievementSchemaTests
{
    private const uint AchievementStatId = 1;
    private const uint CounterStatId = 2;

    [Fact]
    public void Parses_names_descriptions_and_unlock_state()
    {
        CMsgClientGetUserStatsResponse response = BuildResponse(
            unlockTimes: [0, 1_700_000_000]);

        IReadOnlyList<AchievementInfo> achievements = AchievementSchema.Parse(response);

        Assert.Equal(2, achievements.Count);

        AchievementInfo first = achievements[0];
        Assert.Equal("ACH_PLANT", first.ApiName);
        Assert.Equal("Green thumb", first.Name);
        Assert.Equal("Plant 10 plants", first.Description);
        Assert.False(first.Unlocked);
        Assert.Null(first.UnlockedAt);

        AchievementInfo second = achievements[1];
        Assert.Equal("ACH_WIN", second.ApiName);
        Assert.True(second.Unlocked);
        Assert.Equal(1_700_000_000, second.UnlockedAt);
        Assert.True(second.Hidden);
    }

    [Fact]
    public void Reads_the_counter_backing_a_progress_achievement()
    {
        CMsgClientGetUserStatsResponse response = BuildResponse(
            unlockTimes: [0, 0],
            plantsPlanted: 3);

        AchievementInfo planting = AchievementSchema.Parse(response)[0];

        Assert.NotNull(planting.Counter);
        Assert.Equal(3, planting.Counter!.Current);
        Assert.Equal(0, planting.Counter.Min);
        Assert.Equal(10, planting.Counter.Max);
    }

    [Fact]
    public void Missing_stat_value_reads_as_zero_progress()
    {
        // Steam omits stats still at zero rather than sending them.
        CMsgClientGetUserStatsResponse response = BuildResponse(
            unlockTimes: [0, 0],
            plantsPlanted: null);

        Assert.Equal(0, AchievementSchema.Parse(response)[0].Counter!.Current);
    }

    [Fact]
    public void Counter_is_null_on_a_plain_flag_achievement()
    {
        CMsgClientGetUserStatsResponse response = BuildResponse(unlockTimes: [0, 0]);

        Assert.Null(AchievementSchema.Parse(response)[1].Counter);
    }

    [Fact]
    public void Clamps_a_counter_that_overshot_its_target()
    {
        CMsgClientGetUserStatsResponse response = BuildResponse(
            unlockTimes: [0, 0],
            plantsPlanted: 42);

        Assert.Equal(10, AchievementSchema.Parse(response)[0].Counter!.Current);
    }

    [Fact]
    public void Empty_schema_yields_no_achievements()
    {
        Assert.Empty(AchievementSchema.Parse(new CMsgClientGetUserStatsResponse()));
    }

    /// <summary>
    /// Same layout Steam sends: one bitfield stat holding the achievements, one
    /// integer stat holding the counter an achievement tracks.
    /// </summary>
    private static CMsgClientGetUserStatsResponse BuildResponse(
        IReadOnlyList<uint> unlockTimes,
        uint? plantsPlanted = null)
    {
        KeyValue root = new("440");
        KeyValue stats = new("stats");
        root.Children.Add(stats);

        KeyValue bitfield = new(AchievementStatId.ToString(CultureInfo.InvariantCulture));
        bitfield.Children.Add(new KeyValue("type", "4"));
        KeyValue bits = new("bits");
        bitfield.Children.Add(bits);
        stats.Children.Add(bitfield);

        bits.Children.Add(Bit(
            "0", "ACH_PLANT", "Green thumb", "Plant 10 plants", hidden: false, withProgress: true));
        bits.Children.Add(Bit(
            "1", "ACH_WIN", "Winner", "Win a match", hidden: true, withProgress: false));

        KeyValue counter = new(CounterStatId.ToString(CultureInfo.InvariantCulture));
        counter.Children.Add(new KeyValue("type", "1"));
        counter.Children.Add(new KeyValue("name", "plants_planted"));
        stats.Children.Add(counter);

        using MemoryStream stream = new();
        root.SaveToStream(stream, asBinary: true);

        CMsgClientGetUserStatsResponse response = new()
        {
            game_id = 440,
            schema = stream.ToArray(),
        };

        CMsgClientGetUserStatsResponse.Achievement_Blocks block = new()
        {
            achievement_id = AchievementStatId,
        };
        block.unlock_time.AddRange(unlockTimes);
        response.achievement_blocks.Add(block);

        if (plantsPlanted is { } value)
        {
            response.stats.Add(new CMsgClientGetUserStatsResponse.Stats
            {
                stat_id = CounterStatId,
                stat_value = value,
            });
        }

        return response;
    }

    private static KeyValue Bit(
        string index,
        string apiName,
        string name,
        string description,
        bool hidden,
        bool withProgress)
    {
        KeyValue bit = new(index);
        bit.Children.Add(new KeyValue("name", apiName));

        KeyValue display = new("display");
        display.Children.Add(new KeyValue("name", name));
        display.Children.Add(new KeyValue("desc", description));
        display.Children.Add(new KeyValue("hidden", hidden ? "1" : "0"));
        display.Children.Add(new KeyValue("icon", $"{apiName}.jpg"));
        display.Children.Add(new KeyValue("icon_gray", $"{apiName}_gray.jpg"));
        bit.Children.Add(display);

        if (withProgress)
        {
            KeyValue progress = new("progress");
            KeyValue value = new("value");
            value.Children.Add(new KeyValue("operation", "statvalue"));
            value.Children.Add(new KeyValue("operand1", "plants_planted"));
            progress.Children.Add(value);
            progress.Children.Add(new KeyValue("min_val", "0"));
            progress.Children.Add(new KeyValue("max_val", "10"));
            bit.Children.Add(progress);
        }

        return bit;
    }
}
