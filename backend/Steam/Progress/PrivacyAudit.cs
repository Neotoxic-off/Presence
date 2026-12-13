using SteamKit2.Internal;

namespace Presence.Steam.Progress;

/// <summary>A privacy setting that hides part of the profile from other people.</summary>
internal sealed record PrivacyWarning(string Setting, string Feature, string Message);

/// <summary>Each setting is "public", "friendsOnly", "private" or "unknown".</summary>
internal sealed record PrivacyReport(
    string Profile,
    string Inventory,
    string GameDetails,
    string Friends,
    IReadOnlyList<PrivacyWarning> Warnings,
    string SettingsUrl);

/// <summary>Reads the account's Steam privacy settings and says what other people cannot see.</summary>
internal static class PrivacyAudit
{
    public const string SettingsUrl = "https://steamcommunity.com/my/edit/settings";

    public const string Public = "public";

    /// <summary>Steam's ECommunityPrivacyState: 1 private, 2 friends only, 3 public.</summary>
    public static string StateOf(int privacyState) => privacyState switch
    {
        1 => "private",
        2 => "friendsOnly",
        3 => Public,
        _ => "unknown",
    };

    public static PrivacyReport Build(CPrivacySettings settings)
    {
        string gameDetails = StateOf(settings.privacy_state_ownedgames);
        string inventory = StateOf(settings.privacy_state_inventory);
        List<PrivacyWarning> warnings = [];

        if (gameDetails is not Public and not "unknown")
        {
            warnings.Add(new PrivacyWarning("gameDetails", "Public hours", "Game details are not public, so other people cannot see the hours on this profile."));
        }

        if (inventory is not Public and not "unknown")
        {
            warnings.Add(new PrivacyWarning("inventory", "Public inventory", "The inventory is not public, so other people cannot see it."));
        }

        return new PrivacyReport(
            StateOf(settings.privacy_state),
            inventory,
            gameDetails,
            StateOf(settings.privacy_state_friendslist),
            warnings,
            SettingsUrl);
    }
}
