using System.Collections.Concurrent;
using System.Text.Json;
using Serilog;

namespace Presence.Steam;

/// <summary>
/// Resolves app ids to game names via the Steam store, with a disk cache in
/// the data volume. Lookups are non-blocking: unknown ids return null and are
/// fetched in the background. An app the store has no name for is cached as
/// empty; a failed lookup is retried after <see cref="RetryDelay"/>, and only
/// in memory, so a rate limit never blanks a name on disk.
/// </summary>
internal sealed class GameNameResolver
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromHours(1);

    private readonly string _path;
    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private ConcurrentDictionary<string, string> _names;
    private readonly ConcurrentDictionary<uint, byte> _pending = new();
    private readonly ConcurrentDictionary<uint, DateTimeOffset> _retryAt = new();

    public GameNameResolver(string path, HttpClient http, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _http = http;
        _clock = clock;
        _logger = logger;
        _names = Load();
    }

    /// <summary>Re-reads the file after a restore replaced it.</summary>
    public void Reload() => _names = Load();

    public string? GetName(uint appId)
    {
        if (_names.TryGetValue(appId.ToString(), out string? name))
        {
            return string.IsNullOrEmpty(name) ? null : name;
        }

        if (_retryAt.TryGetValue(appId, out DateTimeOffset retryAt) && _clock.GetUtcNow() < retryAt)
        {
            return null;
        }

        if (_pending.TryAdd(appId, 0))
        {
            _ = FetchAsync(appId);
        }

        return null;
    }

    /// <summary>Looks the name up on the store and caches the answer, an empty one when the store has none.</summary>
    public async Task FetchAsync(uint appId)
    {
        try
        {
            Uri url = new($"https://store.steampowered.com/api/appdetails?appids={appId}&filters=basic");
            using var document = JsonDocument.Parse(await _http.GetStringAsync(url).ConfigureAwait(false));

            string resolved = "";

            if (document.RootElement.TryGetProperty(appId.ToString(), out JsonElement entry)
                && entry.TryGetProperty("success", out JsonElement success)
                && success.GetBoolean()
                && entry.TryGetProperty("data", out JsonElement data)
                && data.TryGetProperty("name", out JsonElement name))
            {
                resolved = name.GetString() ?? "";
            }

            _names[appId.ToString()] = resolved; // empty = negative cache
            _retryAt.TryRemove(appId, out _);
            Save();
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            _logger.Debug(exception, "Game name lookup failed for {AppId}", appId);
            _retryAt[appId] = _clock.GetUtcNow() + RetryDelay;
        }
        finally
        {
            _pending.TryRemove(appId, out _);
        }
    }

    private ConcurrentDictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                Dictionary<string, string>? stored =
                    JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path));

                if (stored is not null)
                {
                    return new ConcurrentDictionary<string, string>(stored);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read game name cache {Path}", _path);
        }

        return new ConcurrentDictionary<string, string>();
    }

    private void Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(_names));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write game name cache {Path}", _path);
        }
    }
}
