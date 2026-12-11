namespace Presence.Steam;

/// <summary>The avatar hash a logged-on account last reported, null when unknown.</summary>
internal interface IAvatarHashSource
{
    string? GetAvatarHash(string username);
}
