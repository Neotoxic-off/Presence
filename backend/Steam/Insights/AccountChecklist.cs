namespace Presence.Steam.Insights;

/// <summary>
/// One check of the account: its <paramref name="Status"/> (ok, fix or
/// unknown), what was found, how to fix it and Steam's page about it.
/// </summary>
internal sealed record ChecklistItem(string Id, string Label, string Status, string Detail, string Fix, string HelpUrl);

/// <summary>The checks, the Steam level and every sign-in detail change Steam reported, newest first.</summary>
internal sealed record ChecklistReport(
    IReadOnlyList<ChecklistItem> Items,
    uint? SteamLevel,
    IReadOnlyList<CredentialChange> CredentialChanges);

/// <summary>
/// The account checklist, built from what the session already read at logon
/// (<see cref="AccountHealth"/>) and what the insights watcher recorded, so
/// showing it costs no Steam call. A check Steam did not answer is unknown.
/// </summary>
internal static class AccountChecklist
{
    public const string Ok = "ok";
    public const string Fix = "fix";
    public const string Unknown = "unknown";

    private const string NotReadYet = "Unknown until the account logs on";

    public static ChecklistReport Build(AccountHealth? health, CredentialTimes? credentials) => new(
        ItemsOf(health),
        health?.SteamLevel,
        credentials is null ? [] : CredentialChanges.All(credentials));

    /// <summary>"Label: detail" of each check to fix, for the accounts table.</summary>
    public static IReadOnlyList<string> ToFix(AccountHealth? health) =>
        [.. ItemsOf(health).Where(item => item.Status == Fix).Select(item => $"{item.Label}: {item.Detail}")];

    public static IReadOnlyList<ChecklistItem> ItemsOf(AccountHealth? health) =>
    [
        Item(EmailCheck, health?.EmailVerified),
        SteamGuard(health?.SteamGuard),
        Item(PhoneCheck, health?.PhoneVerified),
        Item(LimitedCheck, health?.IsLimited is { } limited ? !limited : null),
        Item(
            VacCheck with { FixDetail = $"Banned on {health?.VacBannedApps?.Count} game{(health?.VacBannedApps?.Count == 1 ? "" : "s")}" },
            health?.VacBannedApps is { } bans ? bans.Count == 0 : null),
        Item(FamilyViewCheck, health?.FamilyView is { } on ? !on : null),
    ];

    private static readonly Check EmailCheck = new(
        "email",
        "Email address",
        "Verified",
        "Not verified",
        "Open the verification email Steam sent, or send a new one from Account details.",
        "https://store.steampowered.com/account/");

    private static readonly Check PhoneCheck = new(
        "phone",
        "Phone number",
        "Attached",
        "None attached",
        "Add a phone number on Steam: it lets you recover the account if you lose access.",
        "https://store.steampowered.com/phone/manage");

    private static readonly Check LimitedCheck = new(
        "limited",
        "Limited account",
        "Not limited",
        "Limited: 5 USD not spent yet",
        "Spend at least 5 USD on Steam, a game or wallet funds, to lift the limits.",
        "https://help.steampowered.com/en/faqs/view/71D3-35C2-AD96-AA3A");

    private static readonly Check VacCheck = new(
        "vac",
        "VAC bans",
        "None",
        "Banned",
        "VAC bans are permanent; they only lock that game's VAC-secured servers.",
        "https://help.steampowered.com/en/faqs/view/571A-97DA-70E9-FF74");

    private static readonly Check FamilyViewCheck = new(
        "family-view",
        "Family View",
        "Off",
        "On: some games are hidden",
        "Turn Family View off in Steam: Settings, Family, then enter its PIN.",
        "https://help.steampowered.com/en/faqs/view/6B1A-66BE-E911-3D98");

    private static readonly Check SteamGuardCheck = new(
        "steam-guard",
        "Steam Guard",
        "Mobile authenticator on",
        "Off",
        "Add the authenticator in the Steam mobile app: Steam Guard tab, then Add authenticator.",
        "https://help.steampowered.com/en/faqs/view/7EFD-3CAE-64D3-1C31");

    /// <summary>Email codes only are better than nothing, but still to fix: the authenticator is what Steam asks for.</summary>
    private static ChecklistItem SteamGuard(string? state) => state switch
    {
        AccountSecurity.Mobile => Item(SteamGuardCheck, true),
        AccountSecurity.Email => Item(SteamGuardCheck with { FixDetail = "Codes by email only" }, false),
        AccountSecurity.None => Item(SteamGuardCheck, false),
        _ => Item(SteamGuardCheck, null),
    };

    /// <summary><paramref name="healthy"/> true is ok, false needs a fix, null was not read.</summary>
    private static ChecklistItem Item(Check check, bool? healthy) => healthy switch
    {
        true => new ChecklistItem(check.Id, check.Label, Ok, check.OkDetail, check.Fix, check.HelpUrl),
        false => new ChecklistItem(check.Id, check.Label, Fix, check.FixDetail, check.Fix, check.HelpUrl),
        null => new ChecklistItem(check.Id, check.Label, Unknown, NotReadYet, check.Fix, check.HelpUrl),
    };

    /// <summary>What one check says when it is ok or not, how to fix it, and Steam's page about it.</summary>
    private sealed record Check(string Id, string Label, string OkDetail, string FixDetail, string Fix, string HelpUrl);
}
