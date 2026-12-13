using SteamKit2.Internal;

namespace Presence.Steam.Insights;

/// <summary>When Steam last saw each sign-in detail change, in Unix seconds; 0 = never.</summary>
internal sealed record CredentialTimes(long PasswordChangedAt, long EmailChangedAt, long PasswordResetAt);

/// <summary>One sign-in detail that changed: what, and when (Unix seconds).</summary>
internal sealed record CredentialChange(string Kind, long At)
{
    public string Label => Kind switch
    {
        CredentialChanges.Password => "Password changed",
        CredentialChanges.Email => "Email changed",
        _ => "Password reset",
    };
}

/// <summary>Password, email and password-reset changes Steam reports for an account.</summary>
internal static class CredentialChanges
{
    public const string Password = "password";
    public const string Email = "email";
    public const string Reset = "reset";

    /// <summary>Where the owner of a hijacked account starts its recovery.</summary>
    public const string RecoveryUrl = "https://help.steampowered.com/en/wizard/HelpWithLoginInfo";

    public static CredentialTimes TimesOf(CCredentials_LastCredentialChangeTime_Response response) => new(
        response.timestamp_last_password_change,
        response.timestamp_last_email_change,
        response.timestamp_last_password_reset);

    /// <summary>Every change Steam ever reported, most recent first.</summary>
    public static IReadOnlyList<CredentialChange> All(CredentialTimes times) =>
        Since(new CredentialTimes(0, 0, 0), times);

    /// <summary>
    /// What changed since <paramref name="previous"/>; nothing on the first
    /// reading, which only records the baseline.
    /// </summary>
    public static IReadOnlyList<CredentialChange> Detect(CredentialTimes? previous, CredentialTimes current) =>
        previous is null ? [] : Since(previous, current);

    public static string Title(IReadOnlyList<CredentialChange> changes) =>
        changes.Count == 1 ? changes[0].Label : "Sign-in details changed";

    public const string Description =
        $"Steam reports a change to this account's sign-in details. Not you? [Recover the account]({RecoveryUrl}).";

    public static IReadOnlyList<(string Name, string Value)> Fields(IReadOnlyList<CredentialChange> changes) =>
        [.. changes.Select(change => (change.Label, $"<t:{change.At}:R>"))];

    private static IReadOnlyList<CredentialChange> Since(CredentialTimes previous, CredentialTimes current)
    {
        List<CredentialChange> changes = [];
        AddWhenNewer(changes, Password, previous.PasswordChangedAt, current.PasswordChangedAt);
        AddWhenNewer(changes, Email, previous.EmailChangedAt, current.EmailChangedAt);
        AddWhenNewer(changes, Reset, previous.PasswordResetAt, current.PasswordResetAt);
        return [.. changes.OrderByDescending(change => change.At)];
    }

    private static void AddWhenNewer(List<CredentialChange> changes, string kind, long before, long now)
    {
        if (now > before)
        {
            changes.Add(new CredentialChange(kind, now));
        }
    }
}
