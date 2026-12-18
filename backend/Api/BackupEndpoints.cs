using System.IO.Compression;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Backups;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Setup;
using Presence.Steam;
using Presence.Users;

namespace Presence.Api;

/// <summary>
/// Zip export/import of the state that can't be rebuilt: accounts, per-account
/// goals, stats, activity log, resolved game names, the Discord webhooks (still
/// encrypted), the in-app notifications, the first-run setup state, the link
/// history, the users (password hashes only) and the refresh tokens. Sessions
/// stay out: a restore signs everyone out but the person restoring. API tokens
/// and the audit trail stay out too: a restore revokes every token, and the
/// trail goes on, recording the restore itself.
/// Artwork and the Steam app catalog are left out — they re-download on their
/// own and would dwarf the archive. So are the sign-in detail change times: older
/// ones would raise false "Not you?" alerts, and the next logon rebuilds them silently.
/// </summary>
internal static class BackupEndpoints
{
    private const long MaxUploadBytes = 32 * 1024 * 1024;
    private const string TokensEntryPrefix = "tokens/";

    /// <summary>Unpacked size cap: the archive is held in memory before anything is written.</summary>
    private const long MaxRestoredBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Archive entry name → the configured path it lives at. Paths are read
    /// from the options rather than assumed, so a custom STATS_PATH round-trips.
    /// </summary>
    private static Dictionary<string, string> FileMap(PresenceOptions options)
    {
        string dataDirectory = Path.GetDirectoryName(options.StatsPath) ?? "/data";

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["accounts.json"] = options.AccountsPath,
            ["stats.json"] = options.StatsPath,
            ["events.json"] = Path.Combine(dataDirectory, "events.json"),
            ["gamenames.json"] = Path.Combine(dataDirectory, "gamenames.json"),
            ["webhooks.json"] = options.WebhooksPath,
            ["notifications.json"] = options.NotificationsPath,
            ["setup.json"] = options.SetupPath,
            ["users.json"] = options.UsersPath,
            ["link-history.json"] = options.LinkHistoryPath,
        };
    }

    /// <summary>Zips the known files and the refresh tokens into <paramref name="destination"/>, left open.</summary>
    internal static void WriteArchive(Stream destination, PresenceOptions options)
    {
        using ZipArchive archive = new(destination, ZipArchiveMode.Create, leaveOpen: true);

        foreach ((string name, string path) in FileMap(options))
        {
            if (File.Exists(path))
            {
                archive.CreateEntryFromFile(path, name);
            }
        }

        if (Directory.Exists(options.TokenDirectory))
        {
            foreach (string path in Directory.GetFiles(options.TokenDirectory, "*.token"))
            {
                archive.CreateEntryFromFile(path, TokensEntryPrefix + Path.GetFileName(path));
            }
        }
    }

    /// <summary>Why a restore would refuse <paramref name="zip"/>, or null when it would accept it.</summary>
    internal static string? ArchiveProblem(Stream zip, PresenceOptions options) => Plan(zip, options).Error;

    public static void MapBackupEndpoints(this WebApplication app)
    {
        app.MapGet("/api/backup", (PresenceOptions options, PresenceManager manager) =>
        {
            // Pending playtime would otherwise be missing from the archive.
            manager.FlushStats();

            MemoryStream buffer = new();
            WriteArchive(buffer, options);
            buffer.Position = 0;
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmm");

            return Results.File(buffer, "application/zip", $"presence-backup-{stamp}.zip");
        })
        .RequireRole(Role.Admin)
        .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);

        // Role: Admin. The daily backups kept on the server, newest first.
        app.MapGet("/api/backup/scheduled", (PresenceOptions options, ScheduledBackups backups) => Results.Ok(new
        {
            directory = options.BackupDirectory,
            kept = ScheduledBackups.Kept,
            backups = backups.List(),
        }))
        .RequireRole(Role.Admin)
        .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);

        app.MapPost("/api/restore", async (
            HttpRequest httpRequest,
            PresenceOptions options,
            IAccountRepository repository,
            PresenceManager manager,
            WebhookStore webhooks,
            NotificationFeed notifications,
            SetupStore setup,
            UserStore users,
            SessionStore sessions,
            ApiTokenStore tokens,
            LinkHistory links,
            SecretCipher cipher) =>
        {
            // A form post or a no-cors fetch cannot send this type.
            if (!IsZip(httpRequest.ContentType))
            {
                return Results.Json(
                    new { error = "expected Content-Type: application/zip" },
                    statusCode: StatusCodes.Status415UnsupportedMediaType);
            }

            using MemoryStream buffer = new();
            await httpRequest.Body.CopyToAsync(buffer).ConfigureAwait(false);

            if (buffer.Length == 0)
            {
                return Results.BadRequest(new
                {
                    error = $"expected a zip body of 1..{MaxUploadBytes / 1024 / 1024} MB",
                });
            }

            buffer.Position = 0;

            // Read and checked in full first: a bad backup never stops the
            // workers nor touches the data folder.
            RestorePlan plan = Plan(buffer, options);

            if (plan.Error is { } error)
            {
                return Results.BadRequest(new { error });
            }

            List<(string Staged, string Path)> staged = [];

            try
            {
                // Written next to their targets first: a full disk fails here,
                // before any worker stops or any file changes.
                await StageAsync(plan.Files, staged).ConfigureAwait(false);

                // Workers hold the files being replaced, and a restored account list
                // must not race a running session.
                await manager.StopAllAsync().ConfigureAwait(false);

                foreach ((string stagedPath, string path) in staged)
                {
                    File.Move(stagedPath, path, overwrite: true);
                }
            }
            finally
            {
                // Only what a failure left behind: moved files are already gone.
                foreach ((string stagedPath, _) in staged)
                {
                    File.Delete(stagedPath);
                }
            }

            // A backup from before the webhook list holds them per account: keep
            // them before the account store drops that retired field.
            if (!plan.Files.Any(file => file.Path == options.WebhooksPath))
            {
                webhooks.Merge(LegacyWebhooks.Read(null, options.AccountsPath, cipher, Serilog.Log.ForContext<WebhookStore>()));
            }

            repository.Reload();
            manager.ReloadData();
            webhooks.Reload();
            notifications.Reload();
            setup.Reload();
            users.Reload();
            sessions.RevokeAllExcept(httpRequest.Headers[SessionAuthenticationHandler.SessionHeader].ToString());
            tokens.RevokeAll();
            // A backup from before this file restores without it: the current one stays.
            links.Reload();
            await manager.StartAllAutoStartAsync(CancellationToken.None).ConfigureAwait(false);

            return Results.Ok(new { restored = plan.Files.Count });
        })
        // Kestrel's default 30 MB cap would otherwise refuse a body the message allows.
        .WithMetadata(new RequestSizeLimitAttribute(MaxUploadBytes))
        .RequireRole(Role.Admin)
        .AddEndpointFilter(ApiTokenEndpoints.SessionOnlyAsync);
    }

    private static async Task StageAsync(
        IReadOnlyList<(string Path, byte[] Content)> files, List<(string Staged, string Path)> staged)
    {
        foreach ((string path, byte[] content) in files)
        {
            new FileInfo(path).Directory?.Create();
            string stagedPath = $"{path}.{Guid.NewGuid():N}.restore";
            staged.Add((stagedPath, path));
            await File.WriteAllBytesAsync(stagedPath, content, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool IsZip(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? type)
        && string.Equals(type.MediaType, "application/zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>The files a restore writes, or why the archive is refused.</summary>
    private sealed record RestorePlan(IReadOnlyList<(string Path, byte[] Content)> Files, string? Error);

    private static RestorePlan Refuse(string error) => new([], error);

    /// <summary>
    /// Reads the known entries only. Anything else in the archive — nested
    /// paths, traversal attempts, stray files — is ignored rather than trusted.
    /// The account list must pass the same checks as the store's own file.
    /// </summary>
    private static RestorePlan Plan(Stream zip, PresenceOptions options)
    {
        Dictionary<string, string> files = FileMap(options);
        List<(string Path, byte[] Content)> planned = [];
        long total = 0;

        try
        {
            using ZipArchive archive = new(zip, ZipArchiveMode.Read);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (TargetPath(entry.FullName, files, options) is not { } target)
                {
                    continue;
                }

                total += entry.Length;

                if (total > MaxRestoredBytes)
                {
                    return Refuse($"the archive unpacks to more than {MaxRestoredBytes / 1024 / 1024} MB");
                }

                planned.Add((target, ReadEntry(entry)));
            }
        }
        catch (InvalidDataException exception)
        {
            return Refuse($"not a readable zip: {exception.Message}");
        }

        if (AccountsProblem(planned, options.AccountsPath) is { } problem)
        {
            return Refuse($"accounts.json is not a valid account list: {problem}");
        }

        // A backup from before users existed has no users.json: the current users stay.
        return UsersProblem(planned, options.UsersPath) is { } usersProblem
            ? Refuse($"users.json is not a valid user list: {usersProblem}")
            : new RestorePlan(planned, null);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using Stream source = entry.Open();
        using MemoryStream content = new();
        source.CopyTo(content);
        return content.ToArray();
    }

    private static string? AccountsProblem(List<(string Path, byte[] Content)> planned, string accountsPath)
    {
        foreach ((string path, byte[] content) in planned.Where(file => file.Path == accountsPath))
        {
            // Decoded like File.ReadAllText, which the store loads it with: a BOM is skipped.
            using MemoryStream bytes = new(content);
            using StreamReader reader = new(bytes);

            if (AccountStoreFile.Parse(reader.ReadToEnd()).Error is { } error)
            {
                return error;
            }
        }

        return null;
    }

    private static string? UsersProblem(List<(string Path, byte[] Content)> planned, string usersPath)
    {
        foreach ((string path, byte[] content) in planned.Where(file => file.Path == usersPath))
        {
            using MemoryStream bytes = new(content);
            using StreamReader reader = new(bytes);

            // Never an empty list: that would reopen the first-admin bootstrap.
            if (UserStore.Problem(reader.ReadToEnd(), allowEmpty: false) is { } error)
            {
                return error;
            }
        }

        return null;
    }

    private static string? TargetPath(
        string entryName,
        Dictionary<string, string> files,
        PresenceOptions options)
    {
        if (files.TryGetValue(entryName, out string? known))
        {
            return known;
        }

        if (!entryName.StartsWith(TokensEntryPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string name = entryName[TokensEntryPrefix.Length..];

        return name.EndsWith(".token", StringComparison.Ordinal)
            && name == Path.GetFileName(name)
                ? Path.Combine(options.TokenDirectory, name)
                : null;
    }
}
