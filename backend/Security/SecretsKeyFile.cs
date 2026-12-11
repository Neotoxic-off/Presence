using System.Security.Cryptography;
using Serilog;

namespace Presence.Security;

/// <summary>
/// The secrets key used when PRESENCE_SECRETS_KEY is unset: generated once into
/// the data volume (mode 600), so secrets are never stored in plaintext.
/// </summary>
internal static class SecretsKeyFile
{
    private const int KeyBytes = 32;

    public static string LoadOrCreate(string path, ILogger logger)
    {
        if (File.Exists(path))
        {
            string stored = File.ReadAllText(path).Trim();
            return stored.Length > 0
                ? stored
                : throw new InvalidOperationException($"Secrets key file {path} is empty; restore it or delete it to start over");
        }

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes));
        FileStreamOptions createNew = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            createNew.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (StreamWriter writer = new(path, createNew))
        {
            writer.Write(key);
        }

        logger.Information("Generated secrets key {Path}: keep it, restoring a backup elsewhere needs it", path);
        return key;
    }
}
