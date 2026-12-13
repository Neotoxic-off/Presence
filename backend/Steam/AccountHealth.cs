using System.Globalization;
using Presence.Notifications;
using SteamKit2.Internal;

namespace Presence.Steam;

/// <summary>
/// Account standing as the CM session reports it. Every field stays null until
/// Steam sends it for this run.
/// </summary>
internal sealed record AccountHealth(
    long? WalletCents = null,
    string? WalletCurrency = null,
    IReadOnlyList<uint>? VacBannedApps = null,
    bool? IsLimited = null,
    // Family View (parental controls) on; null until read.
    bool? FamilyView = null,
    // The account's email address is verified, as Steam sends it at logon.
    bool? EmailVerified = null,
    // mobile | email | none | unknown, read once per logon (see AccountSecurity).
    string? SteamGuard = null,
    bool? PhoneVerified = null,
    uint? SteamLevel = null);

/// <summary>Changes between two health readings that deserve an alert.</summary>
internal sealed record HealthAlerts(IReadOnlyList<uint> NewVacBans, bool BecameLimited, bool FamilyViewOn = false);

internal static class HealthChanges
{
    /// <summary>
    /// New VAC bans and a switch to limited alert; the first reading of a run
    /// is only the baseline, and wallet moves are left to the daily recap.
    /// Family View alerts once per run, on its first reading as on.
    /// </summary>
    public static HealthAlerts Detect(AccountHealth previous, AccountHealth current)
    {
        IReadOnlyList<uint> newBans = previous.VacBannedApps is { } before && current.VacBannedApps is { } after
            ? after.Except(before).ToList()
            : [];

        bool becameLimited = previous.IsLimited == false && current.IsLimited == true;
        bool familyViewOn = previous.FamilyView != true && current.FamilyView == true;

        return new HealthAlerts(newBans, becameLimited, familyViewOn);
    }

    /// <summary>Family View from the parental settings Steam returns; null when it did not answer.</summary>
    public static bool? FamilyViewOf(CParental_GetParentalSettings_Response? response) =>
        response is null ? null : response.settings?.is_enabled == true;

    /// <summary>
    /// Wallet line of the daily recap, with the change since the previous
    /// recap when there is one. Null while the balance is unknown.
    /// </summary>
    public static string? WalletSummary(AccountHealth health, long? previousCents)
    {
        if (health.WalletCents is not { } cents)
        {
            return null;
        }

        string balance = $"{FormatCents(cents)} {health.WalletCurrency}".TrimEnd();
        long delta = cents - (previousCents ?? cents);

        return delta == 0
            ? balance
            : $"{balance} ({(delta > 0 ? "+" : "−")}{FormatCents(Math.Abs(delta))})";
    }

    /// <summary>One line for the recap: what needs a look, or that nothing does.</summary>
    public static string HealthLine(AccountHealth? health, TokenHealth token)
    {
        List<string> issues = [];

        if (health?.VacBannedApps is { Count: > 0 } bans)
        {
            issues.Add($"VAC ×{bans.Count}");
        }

        if (health?.IsLimited == true)
        {
            issues.Add("Limited");
        }

        if (token.State != TokenHealth.Ok)
        {
            issues.Add(token.ExpiresAt is { } expiresAt
                ? $"Login {token.State} <t:{expiresAt}:R>"
                : $"Login {token.State}");
        }

        return issues.Count == 0 ? "OK" : string.Join(" · ", issues);
    }

    /// <summary>The recap colour of an account: red on a VAC ban, orange on any other issue, else green.</summary>
    public static uint HealthColor(AccountHealth? health, TokenHealth token)
    {
        if (health?.VacBannedApps is { Count: > 0 })
        {
            return DiscordNotifier.Red;
        }

        return health?.IsLimited == true || token.State != TokenHealth.Ok ? DiscordNotifier.Orange : DiscordNotifier.Green;
    }

    private static string FormatCents(long cents) =>
        (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
}
