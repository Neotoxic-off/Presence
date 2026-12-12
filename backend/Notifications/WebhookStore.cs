using System.Text.Json;
using Presence.Security;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// A Discord webhook every notification goes to. <paramref name="Url"/> is the
/// stored, encrypted form: the URL is a bearer credential and never leaves the
/// backend. <paramref name="Hint"/> tells webhooks apart without revealing it.
/// </summary>
internal sealed record Webhook(string Id, string Name, string Hint, string Url, DateTimeOffset CreatedAt);

/// <summary>Where to post: the webhook's name (for logs) and its decrypted URL.</summary>
internal sealed record WebhookTarget(string Name, Uri Url);

/// <summary>
/// The Discord webhooks, in webhooks.json in the data volume. Every
/// notification goes to all of them.
/// </summary>
internal sealed class WebhookStore
{
    public const int MaxCount = 10;
    public const int MaxNameLength = 40;

    /// <summary>Discord's own URLs are about 120 characters.</summary>
    public const int MaxUrlLength = 512;

    public const string NameError = "name must be 1-40 characters";
    public const string UrlError = "url must be a Discord webhook URL (https://discord.com/api/webhooks/...)";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly SecretCipher _cipher;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private List<Webhook> _webhooks = [];
    private bool _fileMissing;

    public WebhookStore(string path, SecretCipher cipher, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _cipher = cipher;
        _clock = clock;
        _logger = logger;
        Load();
    }

    /// <summary>Why a trimmed name and URL cannot be stored, or null when they can.</summary>
    public static string? Problem(string name, string url)
    {
        if (name.Length is < 1 or > MaxNameLength)
        {
            return NameError;
        }

        // A real Discord webhook only: anything else would make the app post to any host.
        return url.Length <= MaxUrlLength && DiscordWebhook.IsValid(url) ? null : UrlError;
    }

    public IReadOnlyList<Webhook> GetAll()
    {
        lock (_gate)
        {
            return [.. _webhooks];
        }
    }

    public Webhook? Find(string id)
    {
        lock (_gate)
        {
            return _webhooks.Find(webhook => webhook.Id == id);
        }
    }

    /// <summary>
    /// Stores a webhook that passed <see cref="Problem"/>. The list is left
    /// unchanged when it is full or the file cannot be written.
    /// </summary>
    public (WebhookChange Change, Webhook? Webhook) Add(string name, string url)
    {
        if (Problem(name, url) is { } problem)
        {
            throw new ArgumentException(problem, nameof(url));
        }

        lock (_gate)
        {
            if (_webhooks.Count >= MaxCount)
            {
                return (WebhookChange.Full, null);
            }

            Webhook webhook = Create(name, url);
            _webhooks.Add(webhook);

            if (Save())
            {
                return (WebhookChange.Done, webhook);
            }

            _webhooks.Remove(webhook);
            return (WebhookChange.NotSaved, null);
        }
    }

    /// <summary>Deletes a webhook; it stays when the file cannot be written.</summary>
    public WebhookChange Remove(string id)
    {
        lock (_gate)
        {
            List<Webhook> before = _webhooks;
            List<Webhook> after = before.FindAll(webhook => webhook.Id != id);

            if (after.Count == before.Count)
            {
                return WebhookChange.NotFound;
            }

            _webhooks = after;

            if (Save())
            {
                return WebhookChange.Done;
            }

            _webhooks = before;
            return WebhookChange.NotSaved;
        }
    }

    /// <summary>The webhooks to post to; one that cannot be decrypted is skipped.</summary>
    public IReadOnlyList<WebhookTarget> Targets() => [.. GetAll().Select(Decrypt).OfType<WebhookTarget>()];

    /// <summary>
    /// The URL to post to, or null when the stored value cannot be decrypted
    /// (another secrets key) or is not a Discord webhook (a hand-edited file).
    /// </summary>
    public WebhookTarget? Decrypt(Webhook webhook)
    {
        if (_cipher.Unprotect(webhook.Url) is { } url
            && DiscordWebhook.IsValid(url)
            && Uri.TryCreate(url, UriKind.Absolute, out Uri? target))
        {
            return new WebhookTarget(webhook.Name, target);
        }

        _logger.Warning("Discord webhook {Name} cannot be decrypted with the secrets key; it is skipped", webhook.Name);
        return null;
    }

    /// <summary>
    /// First start only, while there is no webhooks file: adopts the webhooks of
    /// the old configuration (invalid ones and repeated URLs left out), then
    /// writes the file even when there were none, so nothing is imported again
    /// and a list emptied later stays empty.
    /// </summary>
    public void ImportOnce(IEnumerable<(string Name, string Url)> legacy)
    {
        lock (_gate)
        {
            if (_fileMissing)
            {
                Import(legacy);
            }
        }
    }

    /// <summary>
    /// Adds the webhooks of the old configuration whose URL is not stored yet:
    /// a restored backup taken before the webhook list existed keeps them.
    /// </summary>
    public void Merge(IEnumerable<(string Name, string Url)> legacy)
    {
        lock (_gate)
        {
            Import(legacy);
        }
    }

    private void Import(IEnumerable<(string Name, string Url)> legacy)
    {
        HashSet<string> urls = new(_webhooks.Select(webhook => _cipher.Unprotect(webhook.Url)).OfType<string>(), StringComparer.Ordinal);
        List<string> skipped = [];
        int imported = 0;

        foreach ((string name, string url) in legacy)
        {
            string trimmedName = name.Trim();
            string shortName = trimmedName[..Math.Min(trimmedName.Length, MaxNameLength)];
            string trimmedUrl = url.Trim();

            if (Problem(shortName, trimmedUrl) is not null || !urls.Add(trimmedUrl))
            {
                continue;
            }

            if (_webhooks.Count >= MaxCount)
            {
                skipped.Add(shortName);
                continue;
            }

            _webhooks.Add(Create(shortName, trimmedUrl));
            imported++;
        }

        Save();
        _logger.Information("Imported {Count} Discord webhook(s) from the previous configuration", imported);

        if (skipped.Count > 0)
        {
            _logger.Warning(
                "Left out the Discord webhooks of {Names}: at most {Max} are kept, add them again in place of others",
                skipped,
                MaxCount);
        }
    }

    /// <summary>Re-reads the file after a restore replaced it.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            Load();
        }
    }

    private Webhook Create(string name, string url) =>
        new(Guid.NewGuid().ToString("N"), name, HintOf(new Uri(url)), _cipher.Protect(url), _clock.GetUtcNow());

    /// <summary>"discord.com/…/5678": the host and the end of the webhook id, never any of its token.</summary>
    private static string HintOf(Uri url)
    {
        // /api/webhooks/{id}/{token}
        string[] segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string id = segments.Length > 2 ? segments[2] : string.Empty;

        return $"{url.Host}/…/{id[Math.Max(0, id.Length - 4)..]}";
    }

    private void Load()
    {
        _fileMissing = false;

        try
        {
            List<Webhook?>? stored = JsonSerializer.Deserialize<List<Webhook?>>(File.ReadAllText(_path), JsonOptions);

            // JSON can hold nulls the types rule out.
            _webhooks = (stored ?? [])
                .OfType<Webhook>()
                .Where(webhook => webhook is { Id: not null, Name: not null, Hint: not null, Url: not null })
                .ToList();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            _webhooks = [];
            _fileMissing = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Error(exception, "Could not read the Discord webhooks {Path}; starting with none", _path);
            _webhooks = [];
        }
    }

    private bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(_webhooks, JsonOptions));
            _fileMissing = false;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not write the Discord webhooks {Path}", _path);
            return false;
        }
    }
}

/// <summary>What became of a change to the webhook list.</summary>
internal enum WebhookChange
{
    Done,
    NotFound,
    Full,
    NotSaved,
}
