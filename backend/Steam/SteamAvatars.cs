namespace Presence.Steam;

internal static class SteamAvatars
{
    /// <summary>Steam's default "?" avatar, used until the real hash is known.</summary>
    public const string DefaultHash = "fef49e7fa7e1997310d705b2a6158ff8dc1cdfeb";

    public static string UrlFor(string? hash) =>
        $"https://avatars.akamai.steamstatic.com/{hash ?? DefaultHash}_full.jpg";
}
