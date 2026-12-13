using System.Text.Json;

namespace Presence.Steam.Insights;

/// <summary>
/// One small JSON state file in the data volume, read once at start and
/// rewritten whole. A missing, unreadable or corrupt file reads as a fresh
/// state; a failed write is logged and the state stays in memory.
/// </summary>
internal sealed class JsonStateFile<T>(string path, ILogger logger)
    where T : class, new()
{
    public T Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T() : new T();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.Warning(exception, "Could not read {Path}", path);
            return new T();
        }
    }

    /// <summary>Call under the owner's lock: the state must not change while it is serialized.</summary>
    public void Save(T state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(state));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Warning(exception, "Could not write {Path}", path);
        }
    }
}
