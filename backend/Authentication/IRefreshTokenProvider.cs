using SteamKit2;

namespace Presence.Authentication;

/// <summary>
/// Yields a valid Steam refresh token, from storage or by authenticating.
/// </summary>
internal interface IRefreshTokenProvider
{
    Task<string?> GetTokenAsync(SteamClient client);
}
