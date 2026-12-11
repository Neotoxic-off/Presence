using System.IO.Compression;
using System.Net.Http.Headers;
using Presence.Accounts;
using Presence.Configuration;
using Presence.Steam;

namespace Presence.Api;

/// <summary>
/// Zip export/import of the state that can't be rebuilt: accounts, per-account
/// goals, stats, activity log, resolved game names and the refresh tokens.
/// Artwork and the Steam app catalog are left out — they re-download on their
/// own and would dwarf the archive.
/// </summary>
public static class BackupEndpoints
{
    private const long MaxUploadBytes = 32 * 1024 * 1024;
    private const string TokensEntryPrefix = "tokens/";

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
        };
    }

    public static void MapBackupEndpoints(this WebApplication app)
    {
        app.MapGet("/api/backup", (PresenceOptions options, PresenceManager manager) =>
        {
            // Pending playtime would otherwise be missing from the archive.
            manager.FlushStats();

            MemoryStream buffer = new();

            using (ZipArchive archive = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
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
                        archive.CreateEntryFromFile(
                            path, TokensEntryPrefix + Path.GetFileName(path));
                    }
                }
            }

            buffer.Position = 0;
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmm");

            return Results.File(buffer, "application/zip", $"presence-backup-{stamp}.zip");
        });

        app.MapPost("/api/restore", async (
            HttpRequest httpRequest,
            PresenceOptions options,
            IAccountRepository repository,
            PresenceManager manager) =>
        {
            // A form post or a no-cors fetch cannot send this type.
            if (!IsZip(httpRequest.ContentType))
            {
                return Results.Json(
                    new { error = "expected Content-Type: application/zip" },
                    statusCode: StatusCodes.Status415UnsupportedMediaType);
            }

            using MemoryStream buffer = new();
            await httpRequest.Body.CopyToAsync(buffer);

            if (buffer.Length == 0 || buffer.Length > MaxUploadBytes)
            {
                return Results.BadRequest(new
                {
                    error = $"expected a zip body of 1..{MaxUploadBytes / 1024 / 1024} MB",
                });
            }

            buffer.Position = 0;

            // Workers hold the files being replaced, and a restored account list
            // must not race a running session.
            await manager.StopAllAsync();

            try
            {
                int written = Extract(buffer, options);
                repository.Reload();
                await manager.StartAllAutoStartAsync(CancellationToken.None);

                return Results.Ok(new { restored = written });
            }
            catch (InvalidDataException exception)
            {
                return Results.BadRequest(new { error = $"not a readable zip: {exception.Message}" });
            }
        });
    }

    private static bool IsZip(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? type)
        && string.Equals(type.MediaType, "application/zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extracts the known entries only. Anything else in the archive — nested
    /// paths, traversal attempts, stray files — is ignored rather than trusted.
    /// </summary>
    private static int Extract(Stream zip, PresenceOptions options)
    {
        Dictionary<string, string> files = FileMap(options);
        using ZipArchive archive = new(zip, ZipArchiveMode.Read);
        int written = 0;

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string? target = TargetPath(entry.FullName, files, options);

            if (target is null)
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            written++;
        }

        return written;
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
