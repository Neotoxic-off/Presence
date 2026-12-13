using System.Text.Json;
using Presence.Security;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// An integration every notification goes to: a Discord or Slack webhook, a
/// Telegram bot, an ntfy topic… <paramref name="Secret"/> is the stored,
/// encrypted <see cref="WebhookSettings"/>: they hold bearer credentials and
/// never leave the backend. <paramref name="Hint"/> tells integrations apart
/// without revealing them. <paramref name="LastDelivery"/> is how its last
/// post went, kept across restarts.
/// </summary>
internal sealed record Webhook(
    string Id,
    WebhookKind Kind,
    string Name,
    string Hint,
    string Secret,
    DateTimeOffset CreatedAt,
    bool Enabled = true,
    DeliveryStatus? LastDelivery = null);

/// <summary>Where to post: the integration's id and name (for logs and status), kind and decrypted settings.</summary>
internal sealed record WebhookTarget(string Id, string Name, WebhookKind Kind, WebhookSettings Settings);

/// <summary>
/// The integrations, in webhooks.json in the data volume. Every notification
/// goes to all the enabled ones.
/// </summary>
internal sealed class WebhookStore
{
    public const int MaxCount = 10;
    public const int MaxNameLength = 40;

    public const string NameError = "name must be 1-40 characters";
    public const string UndecryptableProblem = "cannot be decrypted with the secrets key";
    public const string InvalidSettingsProblem = "has stored settings that are not valid";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static readonly JsonSerializerOptions SettingsOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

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

    /// <summary>Why a trimmed name and settings cannot be stored, or null when they can.</summary>
    public static string? Problem(WebhookKind kind, string name, WebhookSettings settings)
    {
        if (name.Length is < 1 or > MaxNameLength)
        {
            return NameError;
        }

        // A real endpoint of the kind only: anything else would make the app post anywhere.
        return WebhookServices.Of(kind).Problem(settings);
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
    /// Stores an integration that passed <see cref="Problem"/>. The list is left
    /// unchanged when it is full or the file cannot be written.
    /// </summary>
    public (WebhookChange Change, Webhook? Webhook) Add(WebhookKind kind, string name, WebhookSettings settings)
    {
        ThrowIfInvalid(kind, name, settings);

        lock (_gate)
        {
            if (_webhooks.Count >= MaxCount)
            {
                return (WebhookChange.Full, null);
            }

            Webhook webhook = Create(kind, name, settings);
            _webhooks.Add(webhook);

            if (Save())
            {
                return (WebhookChange.Done, webhook);
            }

            _webhooks.Remove(webhook);
            return (WebhookChange.NotSaved, null);
        }
    }

    /// <summary>
    /// Renames, enables or disables an integration. Its settings never change:
    /// a new host with the stored token would let the test message leak it.
    /// It stays as it was when the file cannot be written.
    /// </summary>
    public (WebhookChange Change, Webhook? Webhook) Update(string id, string name, bool enabled)
    {
        lock (_gate)
        {
            int index = _webhooks.FindIndex(webhook => webhook.Id == id);

            if (index < 0)
            {
                return (WebhookChange.NotFound, null);
            }

            Webhook before = _webhooks[index];
            Webhook after = before with { Name = name, Enabled = enabled };
            _webhooks[index] = after;

            if (Save())
            {
                return (WebhookChange.Done, after);
            }

            _webhooks[index] = before;
            return (WebhookChange.NotSaved, null);
        }
    }

    /// <summary>Deletes an integration; it stays when the file cannot be written.</summary>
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

    /// <summary>
    /// The enabled integrations to post to. One that cannot be decrypted is
    /// skipped, and its status says so.
    /// </summary>
    public IReadOnlyList<WebhookTarget> Targets()
    {
        List<WebhookTarget> targets = [];

        foreach (Webhook webhook in GetAll().Where(webhook => webhook.Enabled))
        {
            (WebhookTarget? target, string? problem) = Resolve(webhook);

            if (target is not null)
            {
                targets.Add(target);
            }
            else
            {
                RecordDelivery(webhook.Id, new DeliveryStatus(false, _clock.GetUtcNow(), problem));
            }
        }

        return targets;
    }

    /// <summary>The settings to post with, or null when <see cref="Resolve"/> finds a problem.</summary>
    public WebhookTarget? Decrypt(Webhook webhook) => Resolve(webhook).Target;

    /// <summary>
    /// The settings to post with, or why there are none: the stored value
    /// cannot be decrypted (another secrets key) or is not valid for its kind
    /// (a hand-edited file).
    /// </summary>
    public (WebhookTarget? Target, string? Problem) Resolve(Webhook webhook)
    {
        if (SettingsOf(webhook) is not { } settings)
        {
            _logger.Warning("Integration {Name} cannot be decrypted with the secrets key; it is skipped", webhook.Name);
            return (null, UndecryptableProblem);
        }

        if (WebhookServices.Of(webhook.Kind).Problem(settings) is not null)
        {
            _logger.Warning("Integration {Name} has stored settings that are not valid; it is skipped", webhook.Name);
            return (null, InvalidSettingsProblem);
        }

        return (new WebhookTarget(webhook.Id, webhook.Name, webhook.Kind, settings), null);
    }

    /// <summary>
    /// Keeps <paramref name="status"/> as the integration's last delivery, on
    /// disk too; a failed write only loses the status, which the next post sets again.
    /// </summary>
    public void RecordDelivery(string id, DeliveryStatus status)
    {
        lock (_gate)
        {
            int index = _webhooks.FindIndex(webhook => webhook.Id == id);

            if (index >= 0)
            {
                _webhooks[index] = _webhooks[index] with { LastDelivery = status };
                Save();
            }
        }
    }

    public DeliveryStatus? LastDelivery(string id) => Find(id)?.LastDelivery;

    /// <summary>
    /// First start only, while there is no webhooks file: adopts the Discord
    /// webhooks of the old configuration (invalid ones and repeated URLs left
    /// out), then writes the file even when there were none, so nothing is
    /// imported again and a list emptied later stays empty.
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
    /// Adds the Discord webhooks of the old configuration whose URL is not
    /// stored yet: a restored backup taken before the webhook list existed keeps them.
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
        HashSet<string> urls = new(
            _webhooks.Where(webhook => webhook.Kind == WebhookKind.Discord).Select(webhook => SettingsOf(webhook)?.Url).OfType<string>(),
            StringComparer.Ordinal);
        List<string> skipped = [];
        int imported = 0;

        foreach ((string name, string url) in legacy)
        {
            string trimmedName = name.Trim();
            string shortName = trimmedName[..Math.Min(trimmedName.Length, MaxNameLength)];
            WebhookSettings settings = new(Url: url.Trim());

            if (Problem(WebhookKind.Discord, shortName, settings) is not null || !urls.Add(settings.Url ?? string.Empty))
            {
                continue;
            }

            if (_webhooks.Count >= MaxCount)
            {
                skipped.Add(shortName);
                continue;
            }

            _webhooks.Add(Create(WebhookKind.Discord, shortName, settings));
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

    private static void ThrowIfInvalid(WebhookKind kind, string name, WebhookSettings settings)
    {
        if (Problem(kind, name, settings) is { } problem)
        {
            throw new ArgumentException(problem, nameof(settings));
        }
    }

    private static string HintOf(WebhookKind kind, WebhookSettings settings) => WebhookServices.Of(kind).Hint(settings);

    private Webhook Create(WebhookKind kind, string name, WebhookSettings settings) =>
        new(Guid.NewGuid().ToString("N"), kind, name, HintOf(kind, settings), Protect(settings), _clock.GetUtcNow());

    private string Protect(WebhookSettings settings) => _cipher.Protect(JsonSerializer.Serialize(settings, SettingsOptions));

    /// <summary>
    /// The decrypted settings. A Discord webhook stored before integrations
    /// existed holds its bare URL rather than a settings object.
    /// </summary>
    private WebhookSettings? SettingsOf(Webhook webhook)
    {
        if (_cipher.Unprotect(webhook.Secret) is not { } plain)
        {
            return null;
        }

        if (!plain.StartsWith('{'))
        {
            return new WebhookSettings(Url: plain);
        }

        try
        {
            return JsonSerializer.Deserialize<WebhookSettings>(plain, SettingsOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Load()
    {
        _fileMissing = false;

        try
        {
            List<StoredWebhook?>? stored = JsonSerializer.Deserialize<List<StoredWebhook?>>(File.ReadAllText(_path), JsonOptions);

            // JSON can hold nulls the types rule out.
            List<StoredWebhook> usable = [.. (stored ?? []).OfType<StoredWebhook>().Where(entry => entry.IsUsable)];
            _webhooks = [.. usable.Select(entry => entry.ToWebhook())];

            if (usable.Any(entry => entry.IsLegacy))
            {
                Save();
                _logger.Information("Moved the Discord webhooks to the integration list format");
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            _webhooks = [];
            _fileMissing = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Error(exception, "Could not read the integrations {Path}; starting with none", _path);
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
            _logger.Error(exception, "Could not write the integrations {Path}", _path);
            return false;
        }
    }

    /// <summary>
    /// An entry as read from disk, in either format: before integrations, a
    /// Discord webhook had no kind nor enabled flag and kept its encrypted URL in "url".
    /// </summary>
    private sealed record StoredWebhook(
        string? Id,
        WebhookKind? Kind,
        string? Name,
        string? Hint,
        string? Secret,
        string? Url,
        DateTimeOffset CreatedAt,
        bool? Enabled,
        DeliveryStatus? LastDelivery)
    {
        public bool IsUsable => Id is not null && Name is not null && Hint is not null && (Secret ?? Url) is not null;

        public bool IsLegacy => Kind is null || Secret is null;

        public Webhook ToWebhook() => new(
            Id ?? string.Empty,
            Kind ?? WebhookKind.Discord,
            Name ?? string.Empty,
            Hint ?? string.Empty,
            Secret ?? Url ?? string.Empty,
            CreatedAt,
            Enabled ?? true,
            LastDelivery);
    }
}

/// <summary>What became of a change to the integration list.</summary>
internal enum WebhookChange
{
    Done,
    NotFound,
    Full,
    NotSaved,
}
