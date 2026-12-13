using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Presence.Accounts;
using Presence.Steam;
using QRCoder;
using SteamKit2;
using SteamKit2.Authentication;

namespace Presence.Authentication;

[JsonConverter(typeof(JsonStringEnumConverter<LinkStatus>))]
internal enum LinkStatus
{
    [JsonStringEnumMemberName("pending")]
    Pending,

    [JsonStringEnumMemberName("linked")]
    Linked,

    [JsonStringEnumMemberName("expired")]
    Expired,

    [JsonStringEnumMemberName("failed")]
    Failed,
}

/// <summary>Why no QR link started.</summary>
internal enum LinkRefusal
{
    None,
    UnknownAccount,
    TooManyPending,
    SteamUnavailable,
}

/// <summary>A QR link waiting for its scan: the code to show and when it stops being valid.</summary>
internal sealed record LinkStarted(string Id, string QrImage, DateTimeOffset ExpiresAt);

/// <summary>A started QR link, or why none started.</summary>
internal sealed record LinkStartResult(LinkStarted? Link, LinkRefusal Refusal, string? Error = null);

/// <summary>Where a QR link stands; <paramref name="QrImage"/> is the current code while pending.</summary>
internal sealed record LinkView(LinkStatus Status, string? QrImage, string? Username, string? Error);

/// <summary>
/// Accounts join or renew their refresh token only through a QR code the owner
/// approves in the Steam app, so a leaked password cannot add an account.
/// Links live in memory: at most <see cref="MaxPending"/> wait at once, each
/// expires after <see cref="Lifetime"/>, and a finished one stays readable for
/// <see cref="Retention"/> after its expiry so the last poll sees the outcome.
/// </summary>
internal sealed class QrLinkSessions : IDisposable
{
    public const int MaxPending = 5;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan Retention = TimeSpan.FromMinutes(1);

    private const int QrPixelsPerModule = 8;

    private readonly ISteamQrLogin _steam;
    private readonly IAccountRepository _repository;
    private readonly PresenceManager _manager;
    private readonly LinkHistory _history;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkSession> _sessions = new(StringComparer.Ordinal);

    public QrLinkSessions(
        ISteamQrLogin steam,
        IAccountRepository repository,
        PresenceManager manager,
        LinkHistory history,
        TimeProvider clock,
        ILogger logger)
    {
        _steam = steam;
        _repository = repository;
        _manager = manager;
        _history = history;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Opens a QR link for a new account (<paramref name="username"/> null) or
    /// to re-link an existing one, and returns once Steam handed out the first code.
    /// </summary>
    public async Task<LinkStartResult> StartAsync(string? username)
    {
        if (username is not null && _repository.Find(username) is null)
        {
            return new LinkStartResult(null, LinkRefusal.UnknownAccount);
        }

        if (Open(username) is not { } session)
        {
            return new LinkStartResult(null, LinkRefusal.TooManyPending);
        }

        Task completion = RunAsync(session);
        completion.LogFailure(_logger, "QR link stopped on an error");
        await Task.WhenAny(session.FirstChallenge.Task, completion).ConfigureAwait(false);

        string error;

        lock (_gate)
        {
            if (session.QrImage is { } qrImage)
            {
                return new LinkStartResult(new LinkStarted(session.Id, qrImage, session.ExpiresAt), LinkRefusal.None);
            }

            error = session.View().Error ?? "Steam did not hand out a QR code";
        }

        Cancel(session.Id);
        return new LinkStartResult(null, LinkRefusal.SteamUnavailable, error);
    }

    public LinkView? Get(string id)
    {
        lock (_gate)
        {
            Sweep();
            return _sessions.TryGetValue(id, out LinkSession? session) ? session.View() : null;
        }
    }

    /// <summary>Abandons a link and closes its Steam connection; false when the id is unknown.</summary>
    public bool Cancel(string id)
    {
        LinkSession? session;

        lock (_gate)
        {
            if (!_sessions.Remove(id, out session))
            {
                return false;
            }
        }

        session.Dispose();
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (LinkSession session in _sessions.Values)
            {
                session.Dispose();
            }

            _sessions.Clear();
        }
    }

    private LinkSession? Open(string? username)
    {
        lock (_gate)
        {
            Sweep();

            if (_sessions.Values.Count(session => session.Status == LinkStatus.Pending) >= MaxPending)
            {
                return null;
            }

            LinkSession opened = new(
                Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
                username,
                _clock.GetUtcNow() + Lifetime,
                new CancellationTokenSource(Lifetime, _clock));
            _sessions[opened.Id] = opened;
            return opened;
        }
    }

    /// <summary>Expires pending links past their deadline and forgets every link past its retention.</summary>
    private void Sweep()
    {
        DateTimeOffset now = _clock.GetUtcNow();

        foreach (LinkSession session in _sessions.Values.ToList())
        {
            if (now >= session.ExpiresAt + Retention)
            {
                _sessions.Remove(session.Id);
                session.Dispose();
            }
            else if (now >= session.ExpiresAt && session.Status == LinkStatus.Pending)
            {
                session.Finish(LinkStatus.Expired, null, null);
                session.Abandon();
            }
        }
    }

    private async Task RunAsync(LinkSession session)
    {
        try
        {
            SteamLogin login = await _steam.LoginAsync(url => ShowChallenge(session, url), session.Token)
                .ConfigureAwait(false);
            await LinkAsync(session, login).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Finish(session, LinkStatus.Expired, null, null);
        }
        catch (Exception exception) when (exception
            is AuthenticationException or AsyncJobFailedException or IOException or TimeoutException)
        {
            _logger.Warning("QR link failed: {Error}", exception.Message);
            Finish(session, LinkStatus.Failed, null, $"Steam QR login failed: {exception.Message}");
        }
    }

    private void ShowChallenge(LinkSession session, string challengeUrl)
    {
        string qrImage = "data:image/png;base64," + Convert.ToBase64String(
            PngByteQRCodeHelper.GetQRCode(challengeUrl, QRCodeGenerator.ECCLevel.M, QrPixelsPerModule));

        lock (_gate)
        {
            session.QrImage = qrImage;
        }

        session.FirstChallenge.TrySetResult();
    }

    /// <summary>Stores the approved account's token, creating the account when it is new.</summary>
    private async Task LinkAsync(LinkSession session, SteamLogin login)
    {
        if (!AccountRecord.IsValidUsername(login.AccountName))
        {
            Finish(session, LinkStatus.Failed, null, $"Steam account name '{login.AccountName}' cannot be stored");
            return;
        }

        if (session.RequestedUsername is { } requested
            && !string.Equals(requested, login.AccountName, StringComparison.OrdinalIgnoreCase))
        {
            Finish(
                session,
                LinkStatus.Failed,
                null,
                $"the QR code was approved by Steam account '{login.AccountName}', not '{requested}'");
            return;
        }

        // An account already stored is re-linked, whether or not the request named it.
        AccountRecord? stored = _repository.Find(login.AccountName);
        string username = stored?.Username ?? login.AccountName;

        if (stored is not null && OtherSteamAccount(username, login.RefreshToken) is { } mismatch)
        {
            Finish(session, LinkStatus.Failed, null, mismatch);
            return;
        }

        // The token goes first: a new account without its token could never log on.
        if (!await _manager.SaveLinkedTokenAsync(username, login.RefreshToken).ConfigureAwait(false))
        {
            Finish(session, LinkStatus.Failed, null, $"the refresh token of '{username}' could not be saved to disk");
            return;
        }

        if (stored is null)
        {
            _repository.Upsert(new AccountRecord { Username = username, AppId = 0 });
        }

        await _history.RecordAsync(username, new LinkEvent(
            stored is null ? LinkKind.Linked : LinkKind.Relinked,
            _clock.GetUtcNow().ToUnixTimeSeconds(),
            SteamTokens.GetExpiry(login.RefreshToken)?.ToUnixTimeSeconds())).ConfigureAwait(false);

        _logger.Information("Steam account {Account} linked by QR code", username);
        Finish(session, LinkStatus.Linked, username, null);
    }

    /// <summary>
    /// Why a re-link must not replace the stored token: the approved token
    /// belongs to another SteamID than the one already linked. Null when both
    /// match, or when either SteamID cannot be read (the account name already matched).
    /// </summary>
    private string? OtherSteamAccount(string username, string refreshToken) =>
        _manager.LinkedSteamId(username) is { } linked
        && SteamTokens.GetSteamId(refreshToken) is { } approved
        && approved != linked
            ? $"the QR code was approved by another Steam account (SteamID {approved}) than the one linked to '{username}' (SteamID {linked}); nothing was changed"
            : null;

    private void Finish(LinkSession session, LinkStatus status, string? username, string? error)
    {
        lock (_gate)
        {
            session.Finish(status, username, error);
        }
    }

    /// <summary>One QR link. Its fields change under the owner's lock only.</summary>
    private sealed class LinkSession : IDisposable
    {
        private readonly CancellationTokenSource _lifetime;

        public LinkSession(string id, string? requestedUsername, DateTimeOffset expiresAt, CancellationTokenSource lifetime)
        {
            Id = id;
            RequestedUsername = requestedUsername;
            ExpiresAt = expiresAt;
            _lifetime = lifetime;
            Token = lifetime.Token;
        }

        public string Id { get; }

        public string? RequestedUsername { get; }

        public DateTimeOffset ExpiresAt { get; }

        /// <summary>Cancelled when the link expires, is abandoned or the app stops.</summary>
        public CancellationToken Token { get; }

        public TaskCompletionSource FirstChallenge { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LinkStatus Status { get; private set; } = LinkStatus.Pending;

        public string? QrImage { get; set; }

        private string? Username { get; set; }

        private string? Error { get; set; }

        public LinkView View() =>
            new(Status, Status == LinkStatus.Pending ? QrImage : null, Username, Error);

        /// <summary>The first outcome wins: an expiry cannot overwrite a link that already succeeded.</summary>
        public void Finish(LinkStatus status, string? username, string? error)
        {
            if (Status != LinkStatus.Pending)
            {
                return;
            }

            Status = status;
            Username = username;
            Error = error;
        }

        public void Abandon() => _lifetime.Cancel();

        public void Dispose()
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }
}
