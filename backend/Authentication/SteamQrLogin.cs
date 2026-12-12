using System.Diagnostics.CodeAnalysis;
using SteamKit2;
using SteamKit2.Authentication;

namespace Presence.Authentication;

/// <summary>A QR login on its own Steam connection, closed once the login ends.</summary>
[ExcludeFromCodeCoverage(Justification =
    "Opens a live Steam CM connection, which tests cannot; the link rules live in QrLinkSessions, which is tested.")]
internal sealed class SteamQrLogin : ISteamQrLogin
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    public async Task<SteamLogin> LoginAsync(Action<string> showChallenge, CancellationToken cancellationToken)
    {
        SteamClient client = new();
        CallbackManager callbacks = new(client);
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable onConnected = callbacks.Subscribe<SteamClient.ConnectedCallback>(_ => connected.TrySetResult());
        using IDisposable onDisconnected = callbacks.Subscribe<SteamClient.DisconnectedCallback>(
            _ => connected.TrySetException(new IOException("Steam closed the connection before the QR login started")));
        using var pumping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task pump = PumpAsync(callbacks, pumping.Token);

        try
        {
            client.Connect();
            await connected.Task.WaitAsync(ConnectTimeout, cancellationToken).ConfigureAwait(false);

            QrAuthSession session = await client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
            {
                DeviceFriendlyName = "Presence",
                IsPersistentSession = true,
            }).ConfigureAwait(false);

            showChallenge(session.ChallengeURL);
            session.ChallengeURLChanged = () => showChallenge(session.ChallengeURL);

            AuthPollResult result = await session.PollingWaitForResultAsync(cancellationToken).ConfigureAwait(false);
            return new SteamLogin(result.AccountName, result.RefreshToken);
        }
        finally
        {
            await pumping.CancelAsync().ConfigureAwait(false);
            client.Disconnect();
            await pump.ConfigureAwait(false);
        }
    }

    private static async Task PumpAsync(CallbackManager callbacks, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await callbacks.RunWaitCallbackAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // the login ended
        }
    }
}
