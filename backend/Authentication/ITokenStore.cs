namespace Presence.Authentication;

/// <summary>
/// Persists the Steam refresh token between runs.
/// </summary>
internal interface ITokenStore
{
    string? Load();

    /// <summary>False when the token could not be written.</summary>
    bool Save(string token);

    void Delete();
}
