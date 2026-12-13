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

        IReadOnlyList<AppNotification> items = feed.Page().Items;
        Assert.Equal(["first", "second", "old"], items.Select(item => item.Title));
        Assert.Equal(items.Select(item => item.Id).OrderDescending(), items.Select(item => item.Id));
        Assert.Equal(items.Count, items.Select(item => item.Id).Distinct().Count());
        Assert.Equal(ManualClock.Start.AddMinutes(1), items[0].At);
    }

    [Fact]
    public void Add_IdsBetweenTwoVisibleItems_DoNotCountTheHiddenOnes()
    {
        long withoutHidden = VisibleIdGap(hidden: 0);

        long withHidden = VisibleIdGap(hidden: 3);

        Assert.Equal(withoutHidden, withHidden);
    }

    [Fact]
    public void Add_WhenTheClockGoesBack_StillNumbersAboveTheNewest()
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a")]);
        _clock.Advance(TimeSpan.FromMinutes(-5));

        feed.Add([Draft("b")]);

        IReadOnlyList<AppNotification> items = feed.Page().Items;
        Assert.True(items[0].Id > items[1].Id);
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

        feed.MarkReadUpTo(NewestId(feed));
        feed.Add([Draft("c")]);

        Assert.Equal(1, feed.Page().Unread);
    }

    [Theory]
    [InlineData(2, 0, 2)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1_000_000, 0)]
    public void MarkReadUpTo_NeverMarksAnItemTheClientDidNotSee(int seenIndex, long beyond, int unread)
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a"), Draft("b"), Draft("c")]);

        feed.MarkReadUpTo(feed.Page().Items[seenIndex].Id + beyond);
        feed.Add([Draft("later")]);

        Assert.Equal(unread + 1, feed.Page().Unread);
    }

    [Fact]
    public void MarkReadUpTo_BelowTheMarker_DoesNotMoveItBack()
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a"), Draft("b")]);
        feed.MarkReadUpTo(NewestId(feed));

        feed.MarkReadUpTo(feed.Page().Items[^1].Id);

        Assert.Equal(0, feed.Page().Unread);
    }

    [Fact]
    public void MarkReadUpTo_WithNothingNew_DoesNotRewriteTheFile()
    {
        NotificationFeed feed = Open();
        feed.Add([Draft("a")]);
        feed.MarkReadUpTo(NewestId(feed));
        DateTime written = File.GetLastWriteTimeUtc(FeedPath).AddHours(-1);
        File.SetLastWriteTimeUtc(FeedPath, written);

        feed.MarkReadUpTo(NewestId(feed));

        Assert.Equal(written, File.GetLastWriteTimeUtc(FeedPath));
    }

    [Fact]
    public void ANewInstance_ReadsTheItemsAndTheReadMarkerBack()
    {
        NotificationFeed feed = Open();
        feed.Add([new NotificationDraft("alice", "Title", "Detail", NotificationFeed.Warning)]);
        feed.MarkReadUpTo(NewestId(feed));
        feed.Add([Draft("later")]);

        NotificationPage page = Open().Page();

        Assert.Equal(feed.Page().Items, page.Items);
        Assert.Equal(1, page.Unread);
    }

    [Fact]
    public void Add_AfterEveryItemWasRead_KeepsNumberingAboveTheReadMarker()
    {
        // A marker above the clock's numbering, as a file written by a later clock leaves it.
        long marker = (ManualClock.Start.ToUnixTimeMilliseconds() * 1000) + 5_000_000;
        File.WriteAllText(FeedPath, $$"""{"lastReadId":{{marker}},"items":[]}""");
        NotificationFeed feed = Open();

        feed.Add([Draft("new")]);

        Assert.True(feed.Page().Items[0].Id > marker);
        Assert.Equal(1, feed.Page().Unread);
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

    private static long NewestId(NotificationFeed feed) => feed.Page().Items[0].Id;

    /// <summary>
    /// The id gap a visitor of alice sees between two of her items, a second
    /// apart, with <paramref name="hidden"/> items of bob added in between.
    /// </summary>
    private long VisibleIdGap(int hidden)
    {
        ManualClock clock = new();
        NotificationFeed feed = new(Path.Combine(_directory, $"gap-{hidden}.json"), clock, Logger.None);
        feed.Add([new NotificationDraft("alice", "First", string.Empty, NotificationFeed.Info)]);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        feed.Add([.. Enumerable.Repeat(new NotificationDraft("bob", "Hidden", string.Empty, NotificationFeed.Info), hidden)]);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        feed.Add([new NotificationDraft("alice", "Second", string.Empty, NotificationFeed.Info)]);

        IReadOnlyList<AppNotification> visible = feed.Page("visitor", item => item.Username == "alice").Items;
        return visible[0].Id - visible[1].Id;
    }

    private NotificationFeed Open() => new(FeedPath, _clock, Logger.None);
}
