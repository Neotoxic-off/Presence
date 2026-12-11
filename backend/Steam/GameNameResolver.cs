using System.Collections.Concurrent;
using System.Text.Json;
using Serilog;

namespace Presence.Steam;

/// <summary>
/// Resolves app ids to game names via the Steam store, with a disk cache in
/// the data volume. Lookups are non-blocking: unknown ids return null and are
/// fetched in the background; failures are negative-cached to avoid hammering.
/// </summary>
internal sealed class GameNameResolver
{

    private readonly string _path;
    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private ConcurrentDictionary<string, string> _names;
    private readonly ConcurrentDictionary<uint, byte> _pending = new();

    public GameNameResolver(string path, HttpClient http, ILogger logger)
    {
        _path = path;
        _http = http;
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

        if (_pending.TryAdd(appId, 0))
        {
            _ = FetchAsync(appId);
        }

        return null;
    }

    /// <summary>Looks the name up on the store and caches the answer, an empty one on failure.</summary>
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
            Save();
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            _logger.Debug(exception, "Game name lookup failed for {AppId}", appId);
            _names[appId.ToString()] = "";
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

            File.WriteAllText(_path, JsonSerializer.Serialize(_names));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write game name cache {Path}", _path);
        }
    }
}
