using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Backups;
using Presence.Configuration;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>A daily backup on the server: the newest seven kept, never one that would not restore.</summary>
public sealed class ScheduledBackupsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-backups-").FullName;
    private readonly ManualClock _clock = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private PresenceOptions Options => new()
    {
        TokenDirectory = Path.Combine(_directory, "tokens"),
        AccountsPath = Path.Combine(_directory, "accounts.json"),
        ImagesDirectory = Path.Combine(_directory, "images"),
        StatsPath = Path.Combine(_directory, "stats.json"),
        CatalogPath = Path.Combine(_directory, "app-catalog.json"),
        FreeGamesPath = Path.Combine(_directory, "free-games.json"),
        BackupDirectory = Path.Combine(_directory, "backups"),
    };

    private ScheduledBackups Backups => new(Options, _clock, Logger.None);

    [Fact]
    public async Task BackUp_WritesTheSameArchiveAsTheBackupButton()
    {
        await File.WriteAllTextAsync(Options.AccountsPath, """[{"username":"alice"}]""");
        Directory.CreateDirectory(Options.TokenDirectory);
        await File.WriteAllTextAsync(Path.Combine(Options.TokenDirectory, "alice.token"), "refresh");

        BackupFile? written = Backups.BackUp();

        await using ZipArchive archive = await ZipFile.OpenReadAsync(
            Path.Combine(Options.BackupDirectory, written?.Name ?? "missing"), CancellationToken.None);
        Assert.Equal("presence-backup-20261201-120000.zip", written?.Name);
        Assert.Equal(["accounts.json", "tokens/alice.token"], archive.Entries.Select(entry => entry.FullName).Order());
    }

    [Fact]
    public async Task BackUp_KeepsTheNewestSeven()
    {
        await File.WriteAllTextAsync(Options.AccountsPath, "[]");
        ScheduledBackups backups = Backups;

        foreach (int _ in Enumerable.Range(0, 9))
        {
            backups.BackUp();
            _clock.Advance(ScheduledBackups.Interval);
        }

        IReadOnlyList<BackupFile> kept = backups.List();
        Assert.Equal(ScheduledBackups.Kept, kept.Count);
        Assert.Equal(ManualClock.Start + TimeSpan.FromDays(8), kept[0].CreatedAt);
        Assert.Equal(ManualClock.Start + TimeSpan.FromDays(2), kept[^1].CreatedAt);
    }

    [Fact]
    public async Task BackUp_OfAnAccountListThatWouldNotRestore_KeepsNothingAndLeavesTheOlderOnes()
    {
        await File.WriteAllTextAsync(Options.AccountsPath, "[]");
        ScheduledBackups backups = Backups;
        BackupFile? good = backups.BackUp();
        _clock.Advance(ScheduledBackups.Interval);
        await File.WriteAllTextAsync(Options.AccountsPath, "[{ not json");

        BackupFile? broken = backups.BackUp();

        Assert.Null(broken);
        Assert.Equal(good, Assert.Single(backups.List()));
    }

    [Fact]
    public async Task BackUp_IsReadableByTheOwnerOnly()
    {
        await File.WriteAllTextAsync(Options.AccountsPath, "[]");

        BackupFile? written = Backups.BackUp();

        string path = Path.Combine(Options.BackupDirectory, written?.Name ?? "missing");
        // Windows has no Unix modes; CI runs this on Linux.
        Assert.True(
            OperatingSystem.IsWindows()
            || File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Fact]
    public void List_IgnoresFilesThatAreNotBackups()
    {
        Directory.CreateDirectory(Options.BackupDirectory);
        File.WriteAllText(Path.Combine(Options.BackupDirectory, "presence-backup-notadate.zip"), string.Empty);
        File.WriteAllText(Path.Combine(Options.BackupDirectory, "notes.txt"), string.Empty);

        Assert.Empty(Backups.List());
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(-1, 23)]
    [InlineData(-24, 0)]
    [InlineData(-48, 0)]
    [InlineData(5, 24)]
    public void NextDelay_IsADayAfterTheNewestBackup(int? newestHoursFromNow, int expectedHours)
    {
        DateTimeOffset? newest = newestHoursFromNow is { } hours ? ManualClock.Start + TimeSpan.FromHours(hours) : null;

        Assert.Equal(TimeSpan.FromHours(expectedHours), ScheduledBackups.NextDelay(newest, ManualClock.Start));
    }

    [Fact]
    public async Task ScheduledEndpoint_ListsTheKeptBackupsNewestFirst()
    {
        await using ApiHost host = await ApiHost.StartAsync();
        ScheduledBackups backups = host.Services.GetRequiredService<ScheduledBackups>();
        backups.BackUp();

        JsonElement body = await host.Client.GetFromJsonAsync<JsonElement>(new Uri("/api/backup/scheduled", UriKind.Relative));

        Assert.Equal(ScheduledBackups.Kept, body.GetProperty("kept").GetInt32());
        Assert.StartsWith("presence-backup-", body.GetProperty("backups")[0].GetProperty("name").GetString(), StringComparison.Ordinal);
    }
}
