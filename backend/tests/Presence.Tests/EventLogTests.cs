using System.Text.Json;
using Presence.Notifications;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The dashboard activity log: newest first, capped, and kept across restarts.</summary>
public sealed class EventLogTests : IDisposable
{
    private const int Capacity = 200;

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-events-").FullName;
    private readonly ManualClock _clock = new();

    private string LogPath => Path.Combine(_directory, "events.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Add_RecordsTheEventWithTheCurrentTime()
    {
        EventLog log = Open();

        log.Add("alice", "info", "Logged on");

        Assert.Equal(
            new ActivityEvent("2026-12-01T12:00:00.0000000+00:00", "alice", "info", "Logged on"),
            Assert.Single(log.GetRecent(10)));
    }

    [Fact]
    public void GetRecent_ReturnsTheNewestEventFirst()
    {
        EventLog log = Open();
        log.Add("alice", "info", "first");
        log.Add("alice", "info", "second");

        Assert.Equal(["second", "first"], log.GetRecent(10).Select(entry => entry.Message));
    }

    [Theory]
    [InlineData(int.MinValue, 1)]
    [InlineData(-5, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(int.MaxValue, 3)]
    public void GetRecent_ClampsTheLimitToAtLeastOne(int limit, int expectedCount)
    {
        EventLog log = Open();
        log.Add("alice", "info", "one");
        log.Add("alice", "info", "two");
        log.Add("alice", "info", "three");

        Assert.Equal(expectedCount, log.GetRecent(limit).Count);
    }

    [Fact]
    public void GetRecent_OnAnEmptyLog_IsEmpty()
    {
        Assert.Empty(Open().GetRecent(10));
    }

    [Fact]
    public void Add_PersistsSoANewInstanceReadsTheEvents()
    {
        Open().Add("alice", "warn", "Session conflict");

        IReadOnlyList<ActivityEvent> reloaded = Open().GetRecent(10);

        Assert.Equal("Session conflict", Assert.Single(reloaded).Message);
    }

    [Fact]
    public void Add_AtCapacity_DropsTheOldestEvent()
    {
        var stored = Enumerable.Range(0, Capacity)
            .Select(index => new ActivityEvent("2026-01-01T00:00:00Z", "alice", "info", $"event {index}"))
            .ToList();
        File.WriteAllText(LogPath, JsonSerializer.Serialize(stored));
        EventLog log = Open();

        log.Add("alice", "info", "newest");

        IReadOnlyList<ActivityEvent> recent = log.GetRecent(int.MaxValue);
        Assert.Equal(Capacity, recent.Count);
        Assert.Equal("newest", recent[0].Message);
        Assert.Equal($"event {Capacity - 2}", recent[^1].Message);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("")]
    public void Constructor_WithAnUnreadableFile_StartsEmpty(string content)
    {
        File.WriteAllText(LogPath, content);

        Assert.Empty(Open().GetRecent(10));
    }

    [Fact]
    public void Add_WhenTheFileCannotBeWritten_KeepsTheEventInMemory()
    {
        File.WriteAllText(Path.Combine(_directory, "blocker"), string.Empty);
        EventLog log = new(Path.Combine(_directory, "blocker", "events.json"), _clock, Logger.None);

        log.Add("alice", "error", "Disk full");

        Assert.Equal("Disk full", Assert.Single(log.GetRecent(10)).Message);
    }

    private EventLog Open() => new(LogPath, _clock, Logger.None);
}
