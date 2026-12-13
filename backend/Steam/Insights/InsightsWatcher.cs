using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Presence.Accounts;
using Presence.Notifications;
using Serilog;
using SteamKit2.Internal;

namespace Presence.Steam.Insights;

/// <summary>
/// Background checks on every logged-on account: new sign-ins every 6 hours
/// (and right after logon), borrowed family games at logon, and the daily
/// claim of free Points Shop items, whatever the free-games auto-add setting.
/// </summary>
internal sealed class InsightsWatcher
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan SignInCheckInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan PointsClaimInterval = TimeSpan.FromHours(24);

    private readonly ILiveAccounts _accounts;
    private readonly AccountIdStore _knownSignIns;
    private readonly PointsShop _pointsShop;
    private readonly PerAccountStore<CredentialTimes> _credentials;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSignInCheck = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastPointsClaim = new(StringComparer.OrdinalIgnoreCase);

    public InsightsWatcher(
        ILiveAccounts accounts,
        AccountIdStore knownSignIns,
        PointsShop pointsShop,
        PerAccountStore<CredentialTimes> credentials,
        TimeProvider clock,
        ILogger logger)
    {
        _accounts = accounts;
        _knownSignIns = knownSignIns;
        _pointsShop = pointsShop;
        _credentials = credentials;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Runs once per start, when the account's session is up.</summary>
    public async Task OnLogonAsync(string username)
    {
        if (_accounts.FindLive(username) is not { } account)
        {
            return;
        }

        await CheckSignInsAsync(account).ConfigureAwait(false);
        await CheckCredentialsAsync(account).ConfigureAwait(false);

        if (await FamilySharing.ReadAsync(account).ConfigureAwait(false) is { BorrowedIdledApps: { Count: > 0 } borrowed })
        {
            foreach (BorrowedApp app in borrowed)
            {
                account.AddEvent("warning", FamilySharing.BorrowedMessage(account.NameOf(app.AppId)));
            }
        }
    }

    /// <summary>One pass over the running accounts: each check runs when it is due.</summary>
    public async Task TickAsync()
    {
        DateTimeOffset now = _clock.GetUtcNow();

        foreach (string username in _accounts.RunningUsernames)
        {
            if (_accounts.FindLive(username) is not { } account)
            {
                continue;
            }

            if (Since(_lastSignInCheck, username, now) >= SignInCheckInterval)
            {
                await CheckSignInsAsync(account).ConfigureAwait(false);
                await CheckCredentialsAsync(account).ConfigureAwait(false);
            }

            if (Since(_lastPointsClaim, username, now) >= PointsClaimInterval)
            {
                _lastPointsClaim[username] = now;
                await ClaimFreePointsItemsAsync(account).ConfigureAwait(false);
            }
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Timer loop; every decision is in TickAsync, which is tested.")]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TickInterval, _clock, cancellationToken).ConfigureAwait(false);
                await TickAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>Alerts on tokens never seen before; the first check of an account only records them.</summary>
    private async Task CheckSignInsAsync(ILiveAccount account)
    {
        _lastSignInCheck[account.Username] = _clock.GetUtcNow();

        if (await account.EnumerateTokensAsync().ConfigureAwait(false) is not { } tokens)
        {
            return;
        }

        foreach (SignInSession session in AccountSecurity.NewSignIns(_knownSignIns.Get(account.Username), tokens))
        {
            string message = AccountSecurity.NewSignInMessage(session);
            _logger.Warning("{Account}: {Message}", account.Username, message);
            account.AddEvent("warning", message);
            account.Notify(
                "New sign-in",
                $"A new device signed in to this account. Not you? [Revoke it]({AccountSecurity.DevicesUrl}).",
                DiscordNotifier.Orange,
                AccountSecurity.SignInFields(session),
                AccountSecurity.DevicesUrl);
        }

        await _knownSignIns.SetAsync(account.Username, TokenIds(tokens)).ConfigureAwait(false);
    }

    /// <summary>
    /// Alerts once on a password, email or password-reset change since the
    /// last check; the first check of an account only records the times.
    /// </summary>
    private async Task CheckCredentialsAsync(ILiveAccount account)
    {
        if (await account.GetCredentialChangeTimesAsync().ConfigureAwait(false) is not { } response)
        {
            return;
        }

        CredentialTimes current = CredentialChanges.TimesOf(response);
        IReadOnlyList<CredentialChange> changes = CredentialChanges.Detect(_credentials.Get(account.Username), current);
        await _credentials.UpdateAsync(account.Username, _ => current).ConfigureAwait(false);

        if (changes.Count == 0)
        {
            return;
        }

        string title = CredentialChanges.Title(changes);
        _logger.Warning("{Account}: {Title}", account.Username, title);
        account.AddEvent("warning", $"{title} on Steam — not you? Recover the account");
        account.Notify(
            title,
            CredentialChanges.Description,
            DiscordNotifier.Orange,
            CredentialChanges.Fields(changes),
            CredentialChanges.RecoveryUrl);
    }

    private const string PointsShopUrl = "https://store.steampowered.com/points/shop";

    /// <summary>Notifies once per account, and only for items it did not own before.</summary>
    private async Task ClaimFreePointsItemsAsync(ILiveAccount account)
    {
        if (await _pointsShop.ClaimAsync(account).ConfigureAwait(false) is not { } result)
        {
            return;
        }

        _logger.Information("{Account}: Points Shop auto-claim — {Message}", account.Username, result.Message);

        if (result.Claimed.Count == 0)
        {
            return;
        }

        string items = string.Join(", ", result.Claimed);
        account.AddEvent("success", $"Free Points Shop items claimed — {items}");
        account.Notify(
            result.Claimed.Count == 1 ? "Free Points Shop item" : $"{result.Claimed.Count} free Points Shop items",
            $"{PresenceEmbeds.JoinNames([.. result.Claimed.Select(item => $"**{item}**")])} claimed for free.",
            DiscordNotifier.Green,
            titleUrl: PointsShopUrl);
    }

    private static TimeSpan Since(ConcurrentDictionary<string, DateTimeOffset> last, string username, DateTimeOffset now) =>
        last.TryGetValue(username, out DateTimeOffset at) ? now - at : TimeSpan.MaxValue;

    private static IEnumerable<ulong> TokenIds(CAuthentication_RefreshToken_Enumerate_Response tokens) =>
        tokens.refresh_tokens.Select(token => token.token_id);
}
