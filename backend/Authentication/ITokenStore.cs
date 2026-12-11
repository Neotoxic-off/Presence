namespace Presence.Authentication;

/// <summary>
/// Persists the Steam refresh token between runs.
/// </summary>
internal interface ITokenStore
{
    string? Load();

    void Save(string token);

    void Delete();
}
