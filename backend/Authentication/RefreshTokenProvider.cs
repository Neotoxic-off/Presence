using Presence.Accounts;
using Serilog;
using SteamKit2;
using SteamKit2.Authentication;

namespace Presence.Authentication;

internal sealed class RefreshTokenProvider : IRefreshTokenProvider
{
    private readonly AccountRecord _account;
    private readonly ITokenStore _tokenStore;
    private readonly IAuthenticator _guardAuthenticator;
    private readonly ILogger _logger;

    public RefreshTokenProvider(
        AccountRecord account,
        ITokenStore tokenStore,
        IAuthenticator guardAuthenticator,
        ILogger logger)
    {
        _account = account;
        _tokenStore = tokenStore;
        _guardAuthenticator = guardAuthenticator;
        _logger = logger;
    }

    public async Task<string?> GetTokenAsync(SteamClient client)
    {
        string? storedToken = _tokenStore.Load();

        if (storedToken is not null)
        {
            return storedToken;
        }

        if (string.IsNullOrEmpty(_account.Password))
        {
            _logger.Error("No stored token and no password configured — cannot authenticate");
            return null;
        }

        _logger.Information("No stored token, authenticating with credentials");

        try
        {
            CredentialsAuthSession session = await client.Authentication.BeginAuthSessionViaCredentialsAsync(
                new AuthSessionDetails
                {
                    Username = _account.Username,
                    Password = _account.Password,
                    IsPersistentSession = true,
                    Authenticator = _guardAuthenticator,
                }).ConfigureAwait(false);

            AuthPollResult result = await session.PollingWaitForResultAsync().ConfigureAwait(false);

            _tokenStore.Save(result.RefreshToken);
            _logger.Information("Authentication succeeded for {Account}", result.AccountName);

            return result.RefreshToken;
        }
        catch (Exception exception) when (exception
            is AuthenticationException or AsyncJobFailedException or TaskCanceledException or InvalidOperationException)
        {
            _logger.Error(exception, "Authentication failed");
            return null;
        }
    }
}
