using System.Globalization;
using Presence.Api;
using Presence.Configuration;
using Serilog;

namespace Presence.Backups;

/// <summary>One kept backup archive.</summary>
internal sealed record BackupFile(string Name, DateTimeOffset CreatedAt, long Bytes);

/// <summary>
/// A daily copy of the archive the Backup button downloads, kept in
/// <see cref="PresenceOptions.BackupDirectory"/>: the newest <see cref="Kept"/>
/// stay, readable by the owner only. An archive that would not restore is not
/// kept, so a broken store never pushes the good copies out. The secrets key is
/// never inside: a restore needs the key the backup was made with.
/// </summary>
internal sealed class ScheduledBackups(PresenceOptions options, TimeProvider clock, ILogger logger)
{
    public const int Kept = 7;
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromHours(1);

    private const string Prefix = "presence-backup-";
    private const string Extension = ".zip";
    private const string StampFormat = "yyyyMMdd-HHmmss";

    /// <summary>Backs up once a day, the first time as soon as the newest backup is a day old.</summary>
    public async Task RunAsync(Action flushStats, CancellationToken cancellationToken)
    {
        IReadOnlyList<BackupFile> kept = List();
        TimeSpan wait = NextDelay(kept.Count > 0 ? kept[0].CreatedAt : null, clock.GetUtcNow());

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(wait, clock, cancellationToken).ConfigureAwait(false);
                // Pending playtime would otherwise be missing from the archive.
                flushStats();
                wait = BackUp() is null ? RetryDelay : Interval;
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>Time until the next backup: now without one, else a day after the newest.</summary>
    public static TimeSpan NextDelay(DateTimeOffset? newest, DateTimeOffset now)
    {
        if (newest is not { } last)
        {
            return TimeSpan.Zero;
        }

        TimeSpan wait = last + Interval - now;
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait > Interval ? Interval : wait;
    }

    /// <summary>Writes one backup and removes the oldest past <see cref="Kept"/>; null when none was kept.</summary>
    public BackupFile? BackUp()
    {
        DateTimeOffset now = clock.GetUtcNow();
        string name = Prefix + now.UtcDateTime.ToString(StampFormat, CultureInfo.InvariantCulture) + Extension;
        string path = Path.Combine(options.BackupDirectory, name);

        try
        {
            byte[] archive = Archive();

            if (BackupEndpoints.ArchiveProblem(new MemoryStream(archive), options) is { } problem)
            {
                logger.Error("Scheduled backup not kept, it would not restore: {Problem}", problem);
                return null;
            }

            CreateDirectory();
            AtomicFile.Write(path, archive);
            RestrictToOwner(path);
            Prune();
            logger.Information("Scheduled backup written to {Path}", path);
            return new BackupFile(name, now, archive.Length);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Error(exception, "Scheduled backup to {Path} failed", path);
            return null;
        }
    }

    /// <summary>The kept backups, newest first.</summary>
    public IReadOnlyList<BackupFile> List()
    {
        if (!Directory.Exists(options.BackupDirectory))
        {
            return [];
        }

        return new DirectoryInfo(options.BackupDirectory)
            .GetFiles(Prefix + "*" + Extension)
            .Select(file => (File: file, CreatedAt: StampOf(file.Name)))
            .Where(entry => entry.CreatedAt is not null)
            .OrderByDescending(entry => entry.CreatedAt)
            .Select(entry => new BackupFile(entry.File.Name, entry.CreatedAt!.Value, entry.File.Length))
            .ToList();
    }

    private byte[] Archive()
    {
        using MemoryStream buffer = new();
        BackupEndpoints.WriteArchive(buffer, options);
        return buffer.ToArray();
    }

    private void CreateDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(options.BackupDirectory);
            return;
        }

        Directory.CreateDirectory(
            options.BackupDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>The archive holds password hashes and encrypted refresh tokens.</summary>
    private static void RestrictToOwner(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private void Prune()
    {
        foreach (BackupFile old in List().Skip(Kept))
        {
            File.Delete(Path.Combine(options.BackupDirectory, old.Name));
        }
    }

    private static DateTimeOffset? StampOf(string fileName) =>
        DateTimeOffset.TryParseExact(
            fileName[Prefix.Length..^Extension.Length],
            StampFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out DateTimeOffset createdAt)
            ? createdAt
            : null;
}
