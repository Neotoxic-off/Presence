using System.Diagnostics.CodeAnalysis;
using Serilog;

namespace Presence.Steam;

/// <summary>A logged-on Steam session that can claim licenses: a running worker or a claim-only session.</summary>
internal interface ILicenseSession
{
    Task<FreeLicenseResult> RequestFreeLicensesAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null);

    /// <summary>Which of <paramref name="appIds"/> the account owns; null when its library could not be read.</summary>
    Task<IReadOnlyList<uint>?> OwnedAmongAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages);
}

/// <param name="TokenRejected">Steam refused the stored token itself: trying again before a re-link is pointless.</param>
internal sealed record ClaimLogonFailure(string Reason, bool TokenRejected);

/// <summary>A short Steam logon of a stopped account, only to claim free licenses. Disposing logs off, once.</summary>
internal interface IClaimOnlySession : ILicenseSession, IAsyncDisposable
{
    /// <summary>Logs on and waits for the license list: null once licenses can be claimed, else why not.</summary>
    Task<ClaimLogonFailure?> OpenAsync();
}

/// <summary>
/// <see cref="IClaimOnlySession"/> over a <see cref="SteamPresenceWorker"/> in
/// claim-only mode: it logs on with the stored refresh token like a started
/// account, but shows no game, sends no persona state, never reconnects and
/// never writes the token.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Runs a live Steam CM session, which tests cannot open; PresenceManager's use of it is tested with a fake.")]
internal sealed class ClaimOnlySession : IClaimOnlySession
{
    private static readonly TimeSpan LogOffWait = TimeSpan.FromSeconds(10);

    private readonly SteamPresenceWorker _worker;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private Task _run = Task.CompletedTask;
    private Task? _closing;

    public ClaimOnlySession(SteamPresenceWorker worker, ILogger logger)
    {
        _worker = worker;
        _logger = logger;

        // The first license list: the session is logged on and knows what the account owns.
        worker.FirstLogon = () =>
        {
            _ready.TrySetResult();
            return Task.CompletedTask;
        };
    }

    public async Task<ClaimLogonFailure?> OpenAsync()
    {
        _run = Task.Run(() => _worker.RunAsync(_stop.Token));
        _run.LogFailure(_logger, "Claim-only session crashed");

        Task first = await Task.WhenAny(_ready.Task, _run).ConfigureAwait(false);

        return first == _ready.Task
            ? null
            : new ClaimLogonFailure(_worker.LastError ?? "Steam closed the connection before the logon", _worker.TokenRejected);
    }

    public Task<FreeLicenseResult> RequestFreeLicensesAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages = null) =>
        _worker.RequestFreeLicensesAsync(appIds, freePackages);

    public IStoreSession? Store => _worker.Store;

    public Task<IReadOnlyList<uint>?> OwnedAmongAsync(
        IReadOnlyList<uint> appIds,
        IReadOnlyDictionary<uint, uint>? freePackages) =>
        _worker.OwnedAmongAsync(appIds, freePackages);

    /// <summary>Logs off; a second call, from shutdown and from the claim at once, waits for the same logoff.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _closing ??= CloseAsync();
            return new ValueTask(_closing);
        }
    }

    private async Task CloseAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        // Bounded: neither a slow logoff nor the session's own failure (logged above) holds up the next account.
        await _run.WaitAsync(LogOffWait).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
    }
}
