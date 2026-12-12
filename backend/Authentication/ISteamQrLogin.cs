namespace Presence.Authentication;

/// <summary>A refresh token Steam issued after the owner approved a QR code in the Steam app.</summary>
internal sealed record SteamLogin(string AccountName, string RefreshToken);

/// <summary>Logs on to Steam by QR code; tests replace it.</summary>
internal interface ISteamQrLogin
{
    /// <summary>
    /// Opens a QR login and waits for its approval. <paramref name="showChallenge"/>
    /// receives the URL to encode as a QR code, then each new one Steam rotates in.
    /// Cancelling abandons the login and closes the connection.
    /// </summary>
    Task<SteamLogin> LoginAsync(Action<string> showChallenge, CancellationToken cancellationToken);
}
