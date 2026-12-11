using Presence.Steam;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using SteamKit2;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Schema layouts vary by game: nested roots, ids declared elsewhere than the
/// node name, per-language strings, float counters. Unparseable layouts must
/// come back empty and leave a bounded sample in the log.
/// </summary>
public sealed class AchievementSchemaLayoutTests
{
    private readonly CapturingSink _sink = new();

    private ILogger Logger => new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(_sink).CreateLogger();

    private static KeyValue Node(string name, params KeyValue[] children)
    {
        KeyValue node = new(name);
        node.Children.AddRange(children);
        return node;
    }

    private static KeyValue Leaf(string name, string value) => new(name, value);

    private static KeyValue Bit(string index, string apiName, params KeyValue[] extra) =>
        Node(index, [Leaf("name", apiName), .. extra]);

    private static KeyValue Bitfield(string name, params KeyValue[] bits) => Node(name, Node("bits", bits));

    private static CMsgClientGetUserStatsResponse Response(KeyValue root, uint statId = 1, params uint[] unlockTimes)
    {
        using MemoryStream stream = new();
        root.SaveToStream(stream, asBinary: true);
        CMsgClientGetUserStatsResponse response = new() { schema = stream.ToArray() };
        CMsgClientGetUserStatsResponse.Achievement_Blocks block = new() { achievement_id = statId };
        block.unlock_time.AddRange(unlockTimes);
        response.achievement_blocks.Add(block);
        return response;
    }

    private static CMsgClientGetUserStatsResponse WithStat(CMsgClientGetUserStatsResponse response, uint id, uint value)
    {
        response.stats.Add(new CMsgClientGetUserStatsResponse.Stats { stat_id = id, stat_value = value });
        return response;
    }

    private static KeyValue Progress(string operand, string min, string max) =>
        Node("progress", Node("value", Leaf("operation", "statvalue"), Leaf("operand1", operand)), Leaf("min_val", min), Leaf("max_val", max));

    [Fact]
    public void Parse_EmptySchemaWithLogger_ReturnsEmptyAndLogsWhy()
    {
        IReadOnlyList<AchievementInfo> achievements = AchievementSchema.Parse(new CMsgClientGetUserStatsResponse(), Logger);

        Assert.Empty(achievements);
        Assert.Equal("User stats response carries no schema", Assert.Single(_sink.Events).MessageTemplate.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Parse_SchemaThatIsNotBinaryKeyValues_ReturnsEmpty(bool withLogger)
    {
        CMsgClientGetUserStatsResponse response = new() { schema = [0x0F, 0x41, 0x00] };

        Assert.Empty(AchievementSchema.Parse(response, withLogger ? Logger : null));
    }

    [Fact]
    public void Parse_StatsNestedOneLevelDeeper_FindsThem()
    {
        KeyValue root = Node("440", Node("inner", Node("stats", Bitfield("1", Bit("0", "ACH_A")))));

        IReadOnlyList<AchievementInfo> achievements = AchievementSchema.Parse(Response(root, 1, 5));

        Assert.Equal("ACH_A", Assert.Single(achievements).ApiName);
        Assert.True(achievements[0].Unlocked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Parse_NoStatsNodeAnywhere_ReturnsEmpty(bool withLogger)
    {
        KeyValue root = Node("440", Leaf("version", "3"));

        Assert.Empty(AchievementSchema.Parse(Response(root), withLogger ? Logger : null));
    }

    [Fact]
    public void Parse_NoStatsNodeAnywhere_LogsTheRootChildren()
    {
        AchievementSchema.Parse(Response(Node("440", Leaf("version", "3"))), Logger);

        Assert.Equal("version", _sink.LastScalar("Children"));
    }

    [Fact]
    public void Parse_BitWithoutApiName_IsSkipped()
    {
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("0", ""), Bit("1", "ACH_B"))));

        Assert.Equal(["ACH_B"], AchievementSchema.Parse(Response(root)).Select(achievement => achievement.ApiName));
    }

    [Fact]
    public void Parse_BitsWithNonNumericNames_UseTheirPositionForTheUnlockTime()
    {
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("first", "ACH_A"), Bit("second", "ACH_B"))));

        IReadOnlyList<AchievementInfo> achievements = AchievementSchema.Parse(Response(root, 1, 0, 77));

        Assert.Equal([null, 77L], achievements.Select(achievement => achievement.UnlockedAt));
    }

    [Theory]
    [InlineData("stat_a", "9", 9u)]
    [InlineData("stat_a", null, 0u)]
    public void Parse_NonNumericStatName_KeysUnlocksByDeclaredIdElsePosition(string name, string? declaredId, uint unlockKey)
    {
        KeyValue stat = Bitfield(name, Bit("0", "ACH_A"));
        stat.Children.AddRange(declaredId is null ? [] : [Leaf("id", declaredId)]);
        KeyValue root = Node("440", Node("stats", stat));

        Assert.True(AchievementSchema.Parse(Response(root, unlockKey, 1)).Single().Unlocked);
    }

    [Fact]
    public void Parse_UnlockListShorterThanTheBitIndex_ReadsAsLocked()
    {
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("3", "ACH_D"))));

        Assert.False(AchievementSchema.Parse(Response(root, 1, 5)).Single().Unlocked);
    }

    [Fact]
    public void Parse_UnlockBlockOfAnotherStat_ReadsAsLocked()
    {
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("0", "ACH_A"))));

        Assert.False(AchievementSchema.Parse(Response(root, 2, 5)).Single().Unlocked);
    }

    [Theory]
    [MemberData(nameof(DisplayNames))]
    public void Parse_DisplayName_PrefersEnglishThenFirstLanguageThenApiName(KeyValue? display, string expected)
    {
        KeyValue bit = Bit("0", "ACH_A");
        bit.Children.AddRange(display is null ? [] : [Node("display", display)]);
        KeyValue root = Node("440", Node("stats", Bitfield("1", bit)));

        Assert.Equal(expected, AchievementSchema.Parse(Response(root)).Single().Name);
    }

    public static TheoryData<KeyValue?, string> DisplayNames() => new()
    {
        { Node("name", Leaf("french", "Gagner"), Leaf("english", "Win")), "Win" },
        { Node("name", Leaf("french", "Gagner"), Leaf("german", "Siegen")), "Gagner" },
        { Leaf("name", "Plain"), "Plain" },
        { Leaf("desc", "no name here"), "ACH_A" },
        { null, "ACH_A" },
    };

    [Fact]
    public void Parse_NoDisplayNode_LeavesDescriptionAndIconsEmpty()
    {
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("0", "ACH_A"))));

        AchievementInfo achievement = AchievementSchema.Parse(Response(root)).Single();

        Assert.Equal((null, null, null, false), (achievement.Description, achievement.Icon, achievement.IconGray, achievement.Hidden));
    }

    [Theory]
    [InlineData("2", 2.5f)]
    [InlineData("3", 7.25f)]
    public void Parse_FloatCounterStat_ReadsTheFloatBits(string type, float value)
    {
        KeyValue counter = Node("2", Leaf("type", type), Leaf("name", "distance"));
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("0", "ACH_RUN", Progress("distance", "0", "10"))), counter));
        CMsgClientGetUserStatsResponse response = WithStat(Response(root), 2, (uint)BitConverter.SingleToInt32Bits(value));

        Assert.Equal(value, AchievementSchema.Parse(response).Single().Counter?.Current);
    }

    [Fact]
    public void Parse_ProgressReferencingAStatId_ReadsAnUnnamedCounter()
    {
        KeyValue counter = Node("2", Leaf("type", "1"));
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("0", "ACH_KILLS", Progress("2", "0", "100"))), counter));

        AchievementCounter? read = AchievementSchema.Parse(WithStat(Response(root), 2, 40)).Single().Counter;

        Assert.Equal(new AchievementCounter(40, 0, 100), read);
    }

    [Theory]
    [MemberData(nameof(UnusableProgress))]
    public void Parse_ProgressWithoutOperandOrWithEmptyRange_HasNoCounter(KeyValue progress)
    {
        KeyValue root = Node("440", Node("stats", Bitfield("1", Bit("0", "ACH_A", progress))));

        Assert.Null(AchievementSchema.Parse(Response(root)).Single().Counter);
    }

    public static TheoryData<KeyValue> UnusableProgress() => new()
    {
        Node("progress", Node("value", Leaf("operation", "statvalue")), Leaf("min_val", "0"), Leaf("max_val", "10")),
        Node("progress", Node("value", Leaf("operand1", "")), Leaf("min_val", "0"), Leaf("max_val", "10")),
        Progress("plants", "10", "10"),
        Progress("plants", "10", "5"),
    };

    [Fact]
    public void Parse_StatsWithoutAnyAchievement_LogsABoundedSample()
    {
        KeyValue deep = Node("d0", Node("d1", Node("d2", Node("d3", Node("d4", Node("d5", Leaf("d6", "x")))))));
        KeyValue root = Node("440", Node("stats", deep, Leaf("long", new string('a', 70)), Leaf("third", "3")));

        IReadOnlyList<AchievementInfo> achievements = AchievementSchema.Parse(Response(root), Logger);

        string? sample = _sink.LastScalar("Sample");
        Assert.Empty(achievements);
        Assert.Contains("d4 { …1 children }", sample, StringComparison.Ordinal);
        Assert.Contains($"long = \"{new string('a', 60)}…\"", sample, StringComparison.Ordinal);
        Assert.Contains("…1 more", sample, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_StatsWithoutAnyAchievementAndNoLogger_ReturnsEmpty()
    {
        KeyValue root = Node("440", Node("stats", Leaf("plain", "1")));

        Assert.Empty(AchievementSchema.Parse(Response(root)));
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);

        /// <summary>The string value of <paramref name="property"/> on the last event carrying it.</summary>
        public string? LastScalar(string property) => Events
            .Select(logEvent => logEvent.Properties.GetValueOrDefault(property))
            .OfType<ScalarValue>()
            .Select(value => value.Value as string)
            .LastOrDefault();
    }
}
