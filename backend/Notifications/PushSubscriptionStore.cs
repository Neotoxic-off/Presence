using System.Text.Json;
using System.Text.Json.Serialization;
using Presence.Security;
using Serilog;

namespace Presence.Notifications;

/// <summary>What a phone gets: problems and reached goals, everything its user may see, or nothing.</summary>
[JsonConverter(typeof(PushPresetConverter))]
internal enum PushPreset
{
    Important,
    Everything,
    Off,
}

/// <summary>Names only, "important" on the wire: a number would map to a preset nobody chose.</summary>
internal sealed class PushPresetConverter()
    : JsonStringEnumConverter<PushPreset>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

/// <summary>
/// One browser or phone a user turned notifications on in. The endpoint and
/// keys are the device's credentials: encrypted at rest, never sent back.
/// <paramref name="SessionId"/> is the sign-in session that sent it last (null
/// before this was kept, or from an API token): signing that session out
/// elsewhere stops its pushes.
/// </summary>
internal sealed record PushSubscription(
    string Id,
    string UserId,
    string Endpoint,
    string P256dh,
    string Auth,
    DateTimeOffset CreatedAt,
    PushPreset Preset,
    string? SessionId = null);

internal enum PushChange
{
    Done,
    NotFound,
    TooMany,
    NotSaved,
}

/// <summary>What a subscription must be before it is stored or posted to.</summary>
internal static class PushSubscriptionRules
{
    public const int MaxEndpointLength = 2048;

    public const string EndpointError = "endpoint must be an https URL of a known push service";
    public const string KeysError = "keys must be the subscription's p256dh and auth values";

    private const string Fcm = "fcm.googleapis.com";

    /// <summary>Chrome and Android, Firefox, Edge and Windows, Safari and iOS: nothing else is ever posted to.</summary>
    private static readonly string[] HostSuffixes = [".push.services.mozilla.com", ".notify.windows.com", ".push.apple.com"];

    /// <summary>Why the subscription cannot be stored, or null when it can.</summary>
    public static string? Problem(string endpoint, string p256dh, string auth)
    {
        if (EndpointOf(endpoint) is null)
        {
            return EndpointError;
        }

        return WebPush.IsPublicKey(WebPush.Decode(p256dh)) && WebPush.Decode(auth) is { Length: WebPush.AuthSecretLength }
            ? null
            : KeysError;
    }

    /// <summary>The endpoint when it may be posted to: https on the default port, no credentials, an allowed push service.</summary>
    public static Uri? EndpointOf(string endpoint)
    {
        if (endpoint.Length > MaxEndpointLength
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0)
        {
            return null;
        }

        string host = uri.IdnHost;
        return string.Equals(host, Fcm, StringComparison.OrdinalIgnoreCase)
            || HostSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                ? uri
                : null;
    }
}

/// <summary>
/// The devices phone notifications go to, in push-subscriptions.json in the
/// data volume. Left out of backups: a restored subscription would post to
/// a device that may have changed hands.
/// </summary>
internal sealed class PushSubscriptionStore
{
    public const int MaxPerUser = 10;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly SecretCipher _cipher;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();

    private List<PushSubscription> _subscriptions = [];

    public PushSubscriptionStore(string path, SecretCipher cipher, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _cipher = cipher;
        _clock = clock;
        _logger = logger;
        Load();
    }

    public IReadOnlyList<PushSubscription> GetAll()
    {
        lock (_gate)
        {
            return [.. _subscriptions];
        }
    }

    public IReadOnlyList<PushSubscription> Of(string userId)
    {
        lock (_gate)
        {
            return [.. _subscriptions.Where(subscription => subscription.UserId == userId)];
        }
    }

    /// <summary>
    /// Stores a checked subscription for <paramref name="userId"/>. The same
    /// endpoint again updates its keys and session, and moves to whoever signed in last on that device.
    /// </summary>
    public (PushChange Change, PushSubscription? Subscription) Add(
        string userId, string endpoint, string p256dh, string auth, string? sessionId = null)
    {
        lock (_gate)
        {
            List<PushSubscription> others = [.. _subscriptions.Where(subscription => subscription.Endpoint != endpoint)];
            PushSubscription? own = _subscriptions.FirstOrDefault(
                subscription => subscription.Endpoint == endpoint && subscription.UserId == userId);

            if (own is null && others.Count(subscription => subscription.UserId == userId) >= MaxPerUser)
            {
                return (PushChange.TooMany, null);
            }

            PushSubscription saved = own is null
                ? new(Guid.NewGuid().ToString("N"), userId, endpoint, p256dh, auth, _clock.GetUtcNow(), PushPreset.Important, sessionId)
                : own with { P256dh = p256dh, Auth = auth, SessionId = sessionId };

            return Commit([.. others, saved]) ? (PushChange.Done, saved) : (PushChange.NotSaved, null);
        }
    }

    public (PushChange Change, PushSubscription? Subscription) SetPreset(string userId, string id, PushPreset preset)
    {
        lock (_gate)
        {
            if (FindOwn(userId, id) is not { } found)
            {
                return (PushChange.NotFound, null);
            }

            PushSubscription updated = found with { Preset = preset };
            return Commit([.. _subscriptions.Select(subscription => subscription.Id == id ? updated : subscription)])
                ? (PushChange.Done, updated)
                : (PushChange.NotSaved, null);
        }
    }

    public PushChange Remove(string userId, string id)
    {
        lock (_gate)
        {
            if (FindOwn(userId, id) is null)
            {
                return PushChange.NotFound;
            }

            return Commit([.. _subscriptions.Where(subscription => subscription.Id != id)]) ? PushChange.Done : PushChange.NotSaved;
        }
    }

    /// <summary>A subscription the push service no longer knows, or whose user is gone.</summary>
    public void Drop(string id)
    {
        lock (_gate)
        {
            Commit([.. _subscriptions.Where(subscription => subscription.Id != id)]);
        }
    }

    /// <summary>
    /// After "sign out other sessions" or an own password change: only the
    /// browser that asked keeps the user's pushes, the ones just signed out stop.
    /// </summary>
    public void KeepOnlySession(string userId, string? sessionId)
    {
        lock (_gate)
        {
            Commit([.. _subscriptions.Where(subscription => subscription.UserId != userId
                || (sessionId is not null && subscription.SessionId == sessionId))]);
        }
    }

    /// <summary>
    /// Ties the user's stored subscription for <paramref name="endpoint"/> to
    /// <paramref name="sessionId"/>, keeping its preset. Never adds one: a device removed stays removed.
    /// </summary>
    public PushChange Rebind(string userId, string endpoint, string? sessionId)
    {
        lock (_gate)
        {
            if (_subscriptions.FirstOrDefault(subscription => subscription.Endpoint == endpoint && subscription.UserId == userId) is not { } own)
            {
                return PushChange.NotFound;
            }

            return Commit([.. _subscriptions.Select(subscription => subscription.Id == own.Id ? own with { SessionId = sessionId } : subscription)])
                ? PushChange.Done
                : PushChange.NotSaved;
        }
    }

    /// <summary>The session <paramref name="sessionId"/> was signed out: its browser stops getting pushes.</summary>
    public void RemoveSession(string userId, string sessionId)
    {
        lock (_gate)
        {
            Commit([.. _subscriptions.Where(subscription => subscription.UserId != userId || subscription.SessionId != sessionId)]);
        }
    }

    public void RemoveUser(string userId)
    {
        lock (_gate)
        {
            Commit([.. _subscriptions.Where(subscription => subscription.UserId != userId)]);
        }
    }

    private PushSubscription? FindOwn(string userId, string id) =>
        _subscriptions.FirstOrDefault(subscription => subscription.Id == id && subscription.UserId == userId);

    /// <summary>Keeps <paramref name="next"/> only once it is on disk.</summary>
    private bool Commit(List<PushSubscription> next)
    {
        if (next.SequenceEqual(_subscriptions))
        {
            return true;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(next.Select(Protect), JsonOptions));
            _subscriptions = next;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not write the phone subscriptions {Path}", _path);
            return false;
        }
    }

    private void Load()
    {
        List<StoredSubscription?>? stored;

        try
        {
            stored = JsonSerializer.Deserialize<List<StoredSubscription?>>(File.ReadAllText(_path), JsonOptions);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Error(exception, "Could not read the phone subscriptions {Path}; starting with none", _path);
            return;
        }

        // JSON can hold nulls the types rule out; a subscription the secrets key cannot open is useless.
        List<StoredSubscription?> entries = stored ?? [];
        _subscriptions = [.. entries.Select(Unprotect).OfType<PushSubscription>()];

        if (_subscriptions.Count < entries.Count)
        {
            _logger.Warning("Dropped {Count} phone subscriptions that cannot be read", entries.Count - _subscriptions.Count);
        }
    }

    private StoredSubscription Protect(PushSubscription subscription) =>
        new(
            subscription.Id,
            subscription.UserId,
            _cipher.Protect(subscription.Endpoint),
            _cipher.Protect(subscription.P256dh),
            _cipher.Protect(subscription.Auth),
            subscription.CreatedAt,
            subscription.Preset,
            subscription.SessionId);

    private PushSubscription? Unprotect(StoredSubscription? stored)
    {
        if (stored is not { Id: { } id, UserId: { } userId }
            || _cipher.Unprotect(stored.Endpoint) is not { } endpoint
            || _cipher.Unprotect(stored.P256dh) is not { } p256dh
            || _cipher.Unprotect(stored.Auth) is not { } auth
            || PushSubscriptionRules.Problem(endpoint, p256dh, auth) is not null)
        {
            return null;
        }

        return new PushSubscription(id, userId, endpoint, p256dh, auth, stored.CreatedAt, stored.Preset, stored.SessionId);
    }

    private sealed record StoredSubscription(
        string? Id,
        string? UserId,
        string? Endpoint,
        string? P256dh,
        string? Auth,
        DateTimeOffset CreatedAt,
        PushPreset Preset,
        string? SessionId);
}
