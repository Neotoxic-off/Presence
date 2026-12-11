using System.Text.Json;
using Presence.Stats;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Stats back the goals, the charts and the Discord recaps: totals must survive
/// compaction, and the file must actually hit the disk on flush.
/// </summary>
public sealed class PlaytimeStatsStoreTests : IDisposable
{
    /// <summary>A day that is not the 1st, so it can be folded into its month.</summary>
    private static readonly DateTimeOffset Today = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-stats-").FullName;
    private readonly ManualClock _clock = new(Today);
    private readonly List<PlaytimeStatsStore> _stores = [];

    private string StorePath => Path.Combine(_directory, "stats.json");

    public void Dispose()
    {
        _stores.ForEach(store => store.Dispose());
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AddSeconds_TotalsSecondsPerApp()
    {
        PlaytimeStatsStore store = Open();

        store.AddSeconds("farmer", 730, 600);
        store.AddSeconds("farmer", 730, 300);
        store.AddSeconds("farmer", 440, 60);

        Assert.Equal(900, store.GetSeconds("farmer", 730));
        Assert.Equal(new Dictionary<uint, long> { [730] = 900, [440] = 60 }, store.GetBreakdown("farmer"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void AddSeconds_WithNoPositiveTime_RecordsNothing(long seconds)
    {
        PlaytimeStatsStore store = Open();

        store.AddSeconds("farmer", 730, seconds);
        store.Flush();

        Assert.Empty(store.GetBreakdown("farmer"));
        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public async Task AddSeconds_FromManyThreadsAtOnce_LosesNothing()
    {
        PlaytimeStatsStore store = Open();

        await Task.WhenAll(Enumerable.Range(0, 200)
            .Select(index => Task.Run(() => store.AddSeconds($"user{index % 4}", (uint)(index % 3), 1))));

        Assert.Equal(200, Enumerable.Range(0, 4).Sum(user => store.GetBreakdown($"user{user}").Values.Sum()));
    }

    [Theory]
    [InlineData("nobody", 730u)]
    [InlineData("farmer", 999u)]
    public void GetSeconds_ForAnUnknownUserOrApp_IsZero(string username, uint appId)
    {
        PlaytimeStatsStore store = Open();
        store.AddSeconds("farmer", 730, 60);

        Assert.Equal(0, store.GetSeconds(username, appId));
    }

    [Fact]
    public void GetBreakdown_SkipsAppKeysThatAreNotNumbers()
    {
        WriteStore(new() { ["730"] = new() { ["2026-12-05"] = 60 }, ["not-an-app"] = new() { ["2026-12-05"] = 5 } });

        Assert.Equal(new Dictionary<uint, long> { [730] = 60 }, Open().GetBreakdown("farmer"));
    }

    [Fact]
    public void GetDaily_ReturnsEachDayOldestFirstWithZeroForIdleDays()
    {
        PlaytimeStatsStore store = Open();
        store.AddSeconds("farmer", 730, 100);
        _clock.Advance(TimeSpan.FromDays(2));
        store.AddSeconds("farmer", 730, 30);
        store.AddSeconds("farmer", 440, 20);

        IReadOnlyList<KeyValuePair<string, long>> daily = store.GetDaily("farmer", 4);

        Assert.Equal<KeyValuePair<string, long>>(
            [new("2026-12-04", 0), new("2026-12-05", 100), new("2026-12-06", 0), new("2026-12-07", 50)],
            daily);
    }

    [Fact]
    public void GetDaily_WithZeroDays_IsEmpty()
    {
        Assert.Empty(Open().GetDaily("farmer", 0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void GetDaily_WithNegativeDays_Throws(int days)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Open().GetDaily("farmer", days));
    }

    [Fact]
    public void GetDaily_ForAnUnknownUser_IsAllZeros()
    {
        Assert.Equal<KeyValuePair<string, long>>([new("2026-12-04", 0), new("2026-12-05", 0)], Open().GetDaily("nobody", 2));
    }

    [Fact]
    public void Increment_CountsPerUserAndCounter()
    {
        PlaytimeStatsStore store = Open();

        store.Increment("farmer", PlaytimeStatsStore.CounterConnects);
        store.Increment("farmer", PlaytimeStatsStore.CounterConnects);
        store.Increment("farmer", PlaytimeStatsStore.CounterAuths);

        Assert.Equal(
            new Dictionary<string, long>
            {
                [PlaytimeStatsStore.CounterConnects] = 2,
                [PlaytimeStatsStore.CounterAuths] = 1,
            },
            store.GetCounters("farmer"));
    }

    [Fact]
    public void GetCounters_ForAnUnknownUser_IsEmpty()
    {
        Assert.Empty(Open().GetCounters("nobody"));
    }

    [Fact]
    public void Delete_RemovesPlaytimeAndCountersOfThatUserOnly()
    {
        PlaytimeStatsStore store = Open();
        store.AddSeconds("farmer", 730, 60);
        store.Increment("farmer", PlaytimeStatsStore.CounterDisconnects);
        store.AddSeconds("other", 730, 5);

        store.Delete("farmer");

        Assert.Equal(0, store.GetSeconds("farmer", 730));
        Assert.Empty(store.GetCounters("farmer"));
        Assert.Equal(5, store.GetSeconds("other", 730));
    }

    [Fact]
    public void Delete_OfAnUnknownUser_WritesNothing()
    {
        PlaytimeStatsStore store = Open();

        store.Delete("nobody");
        store.Flush();

        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public void Writes_AreDeferredUntilFlush()
    {
        PlaytimeStatsStore store = Open();
        store.AddSeconds("farmer", 730, 600);

        bool writtenBeforeFlush = File.Exists(StorePath);
        store.Flush();

        Assert.False(writtenBeforeFlush);
        Assert.Equal(600, ReadDays()["2026-12-05"]);
    }

    [Fact]
    public void Flush_WhenNothingChanged_WritesNothing()
    {
        Open().Flush();

        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public void Flush_ThenReopen_KeepsTotalsAndCounters()
    {
        PlaytimeStatsStore store = Open();
        store.AddSeconds("farmer", 730, 120);
        store.Increment("farmer", PlaytimeStatsStore.CounterSessionConflicts);
        store.Flush();

        PlaytimeStatsStore reopened = Open();

        Assert.Equal(120, reopened.GetSeconds("farmer", 730));
        Assert.Equal(1, reopened.GetCounters("farmer")[PlaytimeStatsStore.CounterSessionConflicts]);
    }

    [Fact]
    public void Reopen_KeepsUsernameLookupsCaseInsensitive()
    {
        PlaytimeStatsStore store = Open();
        store.AddSeconds("Farmer", 730, 120);
        store.Increment("Farmer", PlaytimeStatsStore.CounterConnects);
        store.Flush();

        PlaytimeStatsStore reopened = Open();

        Assert.Equal(120, reopened.GetSeconds("farmer", 730));
        Assert.Equal(1, reopened.GetCounters("FARMER")[PlaytimeStatsStore.CounterConnects]);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    public void Constructor_WithAnUnreadableFile_StartsEmpty(string content)
    {
        File.WriteAllText(StorePath, content);

        Assert.Empty(Open().GetBreakdown("farmer"));
    }

    [Fact]
    public void Flush_WhenTheFileCannotBeWritten_KeepsTheStatsInMemory()
    {
        File.WriteAllText(Path.Combine(_directory, "blocker"), string.Empty);
        PlaytimeStatsStore store = Track(new(Path.Combine(_directory, "blocker", "stats.json"), _clock, Logger.None));
        store.AddSeconds("farmer", 730, 60);

        store.Flush();

        Assert.Equal(60, store.GetSeconds("farmer", 730));
    }

    [Fact]
    public void Constructor_FoldsOldDaysIntoOneBucketPerMonthWithoutLosingTime()
    {
        WriteStore(new()
        {
            ["730"] = new() { ["2024-01-05"] = 100, ["2024-01-17"] = 200, ["2024-02-03"] = 50, ["2026-12-05"] = 7 },
        });

        PlaytimeStatsStore store = Open();

        Assert.Equal(357, store.GetSeconds("farmer", 730));
        Assert.Equal(
            new Dictionary<string, long> { ["2024-01-01"] = 300, ["2024-02-01"] = 50, ["2026-12-05"] = 7 },
            ReadDays());
    }

    /// <summary>The cutoff is today minus 90 days: 2026-09-06 for 2026-12-05.</summary>
    [Theory]
    [InlineData("2026-12-04", "2026-12-04")]
    [InlineData("2026-09-07", "2026-09-07")]
    [InlineData("2026-09-06", "2026-09-06")]
    [InlineData("2026-09-05", "2026-09-01")]
    [InlineData("2026-09-01", "2026-09-01")]
    [InlineData("2025-02-28", "2025-02-01")]
    public void Constructor_FoldsOnlyDaysOlderThan90Days(string day, string expectedBucket)
    {
        WriteStore(new() { ["730"] = new() { [day] = 42 } });

        Open();

        Assert.Equal(new Dictionary<string, long> { [expectedBucket] = 42 }, ReadDays());
    }

    [Fact]
    public void Flush_OnALaterDay_FoldsDaysThatAgedPast90Days()
    {
        PlaytimeStatsStore store = Open();
        store.AddSeconds("farmer", 730, 100);
        store.Flush();
        _clock.Advance(TimeSpan.FromDays(91));
        store.AddSeconds("farmer", 730, 5);

        store.Flush();

        Assert.Equal(new Dictionary<string, long> { ["2026-12-01"] = 100, ["2027-03-06"] = 5 }, ReadDays());
    }

    private PlaytimeStatsStore Open() => Track(new(StorePath, _clock, Logger.None));

    private PlaytimeStatsStore Track(PlaytimeStatsStore store)
    {
        _stores.Add(store);
        return store;
    }

    private void WriteStore(Dictionary<string, Dictionary<string, long>> apps) =>
        File.WriteAllText(StorePath, JsonSerializer.Serialize(new
        {
            Playtime = new Dictionary<string, Dictionary<string, Dictionary<string, long>>> { ["farmer"] = apps },
            Counters = new Dictionary<string, Dictionary<string, long>>(),
        }));

    private Dictionary<string, long> ReadDays()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(StorePath));

        return document.RootElement
            .GetProperty("Playtime").GetProperty("farmer").GetProperty("730")
            .EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetInt64());
    }
}
