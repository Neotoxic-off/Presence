using Presence.Notifications;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The in-app notifications: newest first, capped, with a read marker kept across restarts.</summary>
public sealed class NotificationFeedTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-notifications-").FullName;
    private readonly ManualClock _clock = new();

    private string FeedPath => Path.Combine(_directory, "notifications.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Add_PutsTheNewestBatchFirstInItsOwnOrder()
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("old")]);
        _clock.Advance(TimeSpan.FromMinutes(1));

        feed.Add([Draft("first"), Draft("second")]);

        Assert.Equal(
            [(3L, "first"), (2L, "second"), (1L, "old")],
            feed.Page().Items.Select(item => (item.Id, item.Title)));
        Assert.Equal(ManualClock.Start.AddMinutes(1), feed.Page().Items[0].At);
    }

    [Fact]
    public void Add_PastTheCapacity_DropsTheOldest()
    {
        NotificationFeed feed = Open();
        feed.Add([.. Enumerable.Range(0, 150).Select(index => Draft($"a{index}"))]);

        feed.Add([.. Enumerable.Range(0, 60).Select(index => Draft($"b{index}"))]);

        IReadOnlyList<AppNotification> items = feed.Page().Items;
        Assert.Equal(NotificationFeed.Capacity, items.Count);
        Assert.Equal(("b0", "a139"), (items[0].Title, items[^1].Title));
    }

    [Fact]
    public void Add_OfABatchLargerThanTheCapacity_KeepsItsFirstItems()
    {
        NotificationFeed feed = Open();

        feed.Add([.. Enumerable.Range(0, NotificationFeed.Capacity + 5).Select(index => Draft($"n{index}"))]);

        Assert.Equal("n199", feed.Page().Items[^1].Title);
    }

    [Fact]
    public void Add_OfNothing_WritesNothing()
    {
        Open().Add([]);

        Assert.False(File.Exists(FeedPath));
    }

    [Fact]
    public void MarkReadUpTo_LeavesOnlyLaterItemsUnread()
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a"), Draft("b")]);
        Assert.Equal(2, feed.Page().Unread);

        feed.MarkReadUpTo(2);
        feed.Add([Draft("c")]);

        Assert.Equal(1, feed.Page().Unread);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 0)]
    [InlineData(99, 0)]
    public void MarkReadUpTo_NeverMarksAnItemTheClientDidNotSee(long upTo, int unread)
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a"), Draft("b"), Draft("c")]);

        feed.MarkReadUpTo(upTo);

        Assert.Equal(unread, feed.Page().Unread);
    }

    [Fact]
    public void MarkReadUpTo_BelowTheMarker_DoesNotMoveItBack()
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a"), Draft("b")]);
        feed.MarkReadUpTo(2);

        feed.MarkReadUpTo(1);

        Assert.Equal(0, feed.Page().Unread);
    }

    [Fact]
    public void MarkReadUpTo_WithNothingNew_DoesNotRewriteTheFile()
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a")]);
        feed.MarkReadUpTo(1);
        DateTime written = File.GetLastWriteTimeUtc(FeedPath).AddHours(-1);
        File.SetLastWriteTimeUtc(FeedPath, written);

        feed.MarkReadUpTo(1);

        Assert.Equal(written, File.GetLastWriteTimeUtc(FeedPath));
    }

    [Fact]
    public void ANewInstance_ReadsTheItemsAndTheReadMarkerBack()
    {
        NotificationFeed feed = Open();
        feed.Add([new NotificationDraft("alice", "Title", "Detail", NotificationFeed.Warning)]);
        feed.MarkReadUpTo(1);
        feed.Add([Draft("later")]);

        NotificationPage page = Open().Page();

        Assert.Equal(feed.Page().Items, page.Items);
        Assert.Equal(1, page.Unread);
    }

    [Fact]
    public void Add_AfterEveryItemWasRead_KeepsNumberingAboveTheReadMarker()
    {
        File.WriteAllText(FeedPath, """{"lastReadId":7,"items":[]}""");
        NotificationFeed feed = Open();

        feed.Add([Draft("new")]);

        Assert.Equal((8L, 1), (feed.Page().Items[0].Id, feed.Page().Unread));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("""{"lastReadId":0,"items":null}""")]
    [InlineData("""{"lastReadId":0,"items":[null,{"id":1,"title":null,"detail":"","level":"info"}]}""")]
    public void Load_OfAnUnusableFile_StartsEmpty(string json)
    {
        File.WriteAllText(FeedPath, json);
        NotificationPage page = Open().Page();

        Assert.Empty(page.Items);
        Assert.Equal(0, page.Unread);
    }

    [Fact]
    public void Reload_PicksUpAFileReplacedOnDisk()
    {
        NotificationFeed stale = Open();
        Open().Add([Draft("restored")]);

        stale.Reload();

        Assert.Equal("restored", Assert.Single(stale.Page().Items).Title);
    }

    [Fact]
    public void Add_WhenTheFileCannotBeWritten_KeepsTheItemInMemory()
    {
        NotificationFeed feed = new(_directory, _clock, Logger.None);

        feed.Add([Draft("a")]);

        Assert.Single(feed.Page().Items);
    }

    private static NotificationDraft Draft(string title) => new(null, title, string.Empty, NotificationFeed.Info);

    private NotificationFeed Open() => new(FeedPath, _clock, Logger.None);
}
