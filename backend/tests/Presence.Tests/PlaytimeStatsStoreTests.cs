using System.Text.Json;
using Presence.Stats;
using Serilog;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Stats back the goals, the charts and the Discord recaps: totals must survive
/// compaction, and the file must actually hit the disk on flush.
/// </summary>
public class PlaytimeStatsStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"presence-stats-{Guid.NewGuid():N}.json");

    private static readonly ILogger Quiet = new LoggerConfiguration().CreateLogger();

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Records_and_totals_seconds_per_app()
    {
        PlaytimeStatsStore store = new(_path, Quiet);

        store.AddSeconds("farmer", 730, 600);
        store.AddSeconds("farmer", 730, 300);
        store.AddSeconds("farmer", 440, 60);

        Assert.Equal(900, store.GetSeconds("farmer", 730));
        Assert.Equal(60, store.GetBreakdown("farmer")[440]);
    }

    [Fact]
    public void Writes_are_deferred_until_flush()
    {
        PlaytimeStatsStore store = new(_path, Quiet);
        store.AddSeconds("farmer", 730, 600);

        // The write timer is 30 s out — nothing should be on disk yet.
        Assert.False(File.Exists(_path));

        store.Flush();

        Assert.True(File.Exists(_path));
        Assert.Contains("730", File.ReadAllText(_path));
    }

    [Fact]
    public void Flush_is_a_no_op_when_nothing_changed()
    {
        PlaytimeStatsStore store = new(_path, Quiet);
        store.Flush();

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Old_days_are_folded_into_one_bucket_per_month_without_losing_time()
    {
        WriteStore(new()
        {
            ["2024-01-05"] = 100,
            ["2024-01-17"] = 200,
            ["2024-02-03"] = 50,
            [DateTime.UtcNow.ToString("yyyy-MM-dd")] = 7,
        });

        // Compaction runs on load.
        PlaytimeStatsStore store = new(_path, Quiet);

        Assert.Equal(357, store.GetSeconds("farmer", 730));

        Dictionary<string, long> days = ReadDays();
        Assert.Equal(300, days["2024-01-01"]);
        Assert.Equal(50, days["2024-02-01"]);
        Assert.DoesNotContain("2024-01-05", days.Keys);
    }

    [Fact]
    public void Recent_days_keep_their_daily_detail()
    {
        string yesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd");
        WriteStore(new() { [yesterday] = 120 });

        PlaytimeStatsStore store = new(_path, Quiet);

        Assert.Contains(yesterday, ReadDays().Keys);
        Assert.Equal(120, store.GetDaily("farmer", 2)[0].Value);
    }

    private void WriteStore(Dictionary<string, long> days) =>
        File.WriteAllText(_path, JsonSerializer.Serialize(new
        {
            Playtime = new Dictionary<string, Dictionary<string, Dictionary<string, long>>>
            {
                ["farmer"] = new() { ["730"] = days },
            },
            Counters = new Dictionary<string, Dictionary<string, long>>(),
        }));

    private Dictionary<string, long> ReadDays()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(_path));

        return document.RootElement
            .GetProperty("Playtime").GetProperty("farmer").GetProperty("730")
            .EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetInt64());
    }
}
