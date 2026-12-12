using Presence.Setup;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The first-run setup state: dates set once from the clock, kept across restarts, never lost silently.</summary>
public sealed class SetupStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-setup-").FullName;
    private readonly ManualClock _clock = new();

    private string StorePath => Path.Combine(_directory, "setup.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Get_WithoutAFile_IsFresh()
    {
        Assert.Equal(SetupState.Fresh, Open().Get());
    }

    [Fact]
    public void AcceptDisclaimer_RecordsTheClockTimeAndKeepsItAcrossARestart()
    {
        SetupChange change = Open().AcceptDisclaimer(complete: false);

        Assert.Equal(SetupChange.Done, change);
        Assert.Equal(new SetupState(ManualClock.Start, null), Open().Get());
    }

    [Fact]
    public void AcceptDisclaimer_ToComplete_ClosesTheSetupToo()
    {
        SetupStore store = Open();

        store.AcceptDisclaimer(complete: true);

        Assert.Equal(new SetupState(ManualClock.Start, ManualClock.Start), store.Get());
    }

    [Fact]
    public void AcceptDisclaimer_Again_KeepsTheFirstDate()
    {
        SetupStore store = Open();
        store.AcceptDisclaimer(complete: false);
        _clock.Advance(TimeSpan.FromHours(1));

        store.AcceptDisclaimer(complete: false);

        Assert.Equal(ManualClock.Start, store.Get().DisclaimerAcceptedAt);
    }

    [Fact]
    public void Complete_BeforeTheDisclaimer_IsRefusedAndWritesNothing()
    {
        SetupStore store = Open();

        SetupChange change = store.Complete();

        Assert.Equal(SetupChange.DisclaimerMissing, change);
        Assert.Equal(SetupState.Fresh, store.Get());
        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public void Complete_AfterTheDisclaimer_RecordsItsOwnDateOnce()
    {
        SetupStore store = Open();
        store.AcceptDisclaimer(complete: false);
        _clock.Advance(TimeSpan.FromMinutes(5));
        store.Complete();
        _clock.Advance(TimeSpan.FromMinutes(5));

        SetupChange again = store.Complete();

        Assert.Equal(SetupChange.Done, again);
        Assert.Equal(new SetupState(ManualClock.Start, ManualClock.Start.AddMinutes(5)), Open().Get());
    }

    [Fact]
    public void AcceptDisclaimer_WhenTheFileCannotBeWritten_SaysSoAndKeepsTheState()
    {
        Directory.CreateDirectory(StorePath);
        SetupStore store = Open();

        SetupChange change = store.AcceptDisclaimer(complete: true);

        Assert.Equal(SetupChange.NotSaved, change);
        Assert.Equal(SetupState.Fresh, store.Get());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("""{"completedAt":"yesterday"}""")]
    [InlineData("null")]
    public void Open_WithAnUnreadableFile_StartsFresh(string content)
    {
        File.WriteAllText(StorePath, content);

        Assert.Equal(SetupState.Fresh, Open().Get());
    }

    [Fact]
    public void Reload_ReadsTheFileARestoreWrote()
    {
        SetupStore store = Open();
        File.WriteAllText(StorePath, """{"disclaimerAcceptedAt":"2026-01-02T03:04:05+00:00","completedAt":null}""");

        store.Reload();

        Assert.Equal(new SetupState(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), null), store.Get());
    }

    private SetupStore Open() => new(StorePath, _clock, Logger.None);
}
