namespace Presence.Api;

/// <summary>Validates the free text shown on the Steam profile as the game being played.</summary>
internal static class CustomGameTitle
{
    // shortcut: Steam documents no limit for game_extra_info; 64 is a conservative guess, raise it once a longer title is seen to display in full.
    public const int MaxLength = 64;

    public static readonly string Error =
        $"customGameTitle must be at most {MaxLength} characters, without control characters";

    /// <summary>
    /// Trims the title; blank turns it off (null). False when it is too long
    /// or carries a control character (newline, tab, escape…).
    /// </summary>
    public static bool TryNormalize(string? raw, out string? title)
    {
        title = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

        return title is null || (title.Length <= MaxLength && !title.Any(char.IsControl));
    }
}
