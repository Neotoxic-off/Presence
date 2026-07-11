namespace Presence.Authentication;

/// <summary>
/// Persists the Steam refresh token between runs.
/// </summary>
public interface ITokenStore
{
    string? Load();

    void Save(string token);

    void Delete();
}
