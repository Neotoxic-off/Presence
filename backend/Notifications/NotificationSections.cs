namespace Presence.Notifications;

/// <summary>
/// The account page tab a notification opens, read from its title: the bell and
/// push both send the reader where the fix or the detail is. Mirrors
/// ACCOUNT_SECTIONS in frontend/lib/account-sections.ts.
/// </summary>
internal static class NotificationSections
{
    public const string Overview = "overview";

    public static string Of(string title) => title switch
    {
        "Logon failed" or "Authentication failed" or "Logged off" or "Steam unavailable" or "Logons limited"
            or "Login expires soon" or "Account limited" or "New VAC ban" or "Family change" => "health",
        "New sign-in" => "security",
        "Key activated" or "Keys activated" or "Licenses removed" or "Free Points Shop item" => "store",
        "Card farming done" or "All goals reached" => "games",
        "Achievement unlocked" => "achievements",
        "Level up" => "profile",
        _ => Overview,
    };

    /// <summary>The account page for <paramref name="username"/>, on the tab <paramref name="title"/> belongs to.</summary>
    public static string AccountUrl(string username, string title)
    {
        string page = $"/accounts/{Uri.EscapeDataString(username)}";
        string section = Of(title);
        return section == Overview ? page : $"{page}?tab={section}";
    }
}
