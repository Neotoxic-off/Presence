using Presence.Authentication;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Steam Guard: codes from the shared secret first (3 tries), then the
/// one-shot guard code, and a clear failure when neither can answer.
/// </summary>
public sealed class SteamGuardAuthenticatorTests
{
    /// <summary>base64("12345678901234567890").</summary>
    private const string SharedSecret = "MTIzNDU2Nzg5MDEyMzQ1Njc4OTA=";

    /// <summary>2026-12-01T12:00:00Z, the start of a 30 s time step.</summary>
    private static readonly DateTimeOffset StepStart = DateTimeOffset.FromUnixTimeSeconds(1796126400);

    private readonly ManualClock _clock = new(StepStart);

    // Expected codes computed independently (Python hmac/sha1, Steam's alphabet).
    [Theory]
    [InlineData(0, "82PC5")]
    [InlineData(29, "82PC5")]
    [InlineData(30, "9468D")]
    public async Task GetDeviceCodeAsync_WithASharedSecret_ReturnsTheTotpOfTheTimeStep(int secondsIntoStep, string expected)
    {
        _clock.Advance(TimeSpan.FromSeconds(secondsIntoStep));

        string code = await Authenticator(SharedSecret, guardCode: null).GetDeviceCodeAsync(false);

        Assert.Equal(expected, code);
    }

    [Fact]
    public async Task GetDeviceCodeAsync_AtTheUnixEpoch_ReturnsTheFirstStepCode()
    {
        _clock.Now = DateTimeOffset.UnixEpoch;

        Assert.Equal("GG5F5", await Authenticator(SharedSecret, guardCode: null).GetDeviceCodeAsync(false));
    }

    [Fact]
    public async Task GetDeviceCodeAsync_OnTheSystemClock_ReturnsFiveSteamAlphabetCharacters()
    {
        string code = await new SteamGuardAuthenticator(SharedSecret, null, Logger.None).GetDeviceCodeAsync(false);

        Assert.Matches("^[23456789BCDFGHJKMNPQRTVWXY]{5}$", code);
    }

    [Fact]
    public async Task GetDeviceCodeAsync_TrimsTheSharedSecret()
    {
        Assert.Equal("82PC5", await Authenticator($"  {SharedSecret}\n", guardCode: null).GetDeviceCodeAsync(false));
    }

    [Fact]
    public async Task GetDeviceCodeAsync_AfterThreeTotpCodes_FallsBackToTheGuardCode()
    {
        SteamGuardAuthenticator authenticator = Authenticator(SharedSecret, " GUARD ");
        await authenticator.GetDeviceCodeAsync(false);
        await authenticator.GetDeviceCodeAsync(true);
        await authenticator.GetDeviceCodeAsync(true);

        string fourth = await authenticator.GetDeviceCodeAsync(false);

        Assert.Equal("GUARD", fourth);
    }

    [Fact]
    public async Task GetDeviceCodeAsync_WithAnInvalidSharedSecret_FallsBackToTheGuardCode()
    {
        Assert.Equal("GUARD", await Authenticator("not base64!", "GUARD").GetDeviceCodeAsync(false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetDeviceCodeAsync_WithoutSecretOrGuardCode_Throws(string? guardCode)
    {
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Authenticator(sharedSecret: null, guardCode).GetDeviceCodeAsync(false));

        Assert.Equal("Steam Guard mobile code required", failure.Message);
    }

    [Fact]
    public async Task GetDeviceCodeAsync_WhenTheGuardCodeWasRejected_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Authenticator(sharedSecret: " ", "GUARD").GetDeviceCodeAsync(true));
    }

    [Fact]
    public async Task GetEmailCodeAsync_WithAGuardCode_ReturnsIt()
    {
        Assert.Equal("MAIL1", await Authenticator(SharedSecret, "MAIL1").GetEmailCodeAsync("a***@example.com", false));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("MAIL1", true)]
    public async Task GetEmailCodeAsync_WithoutAUsableCode_ThrowsNamingTheAddress(string? guardCode, bool previousWasIncorrect)
    {
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Authenticator(SharedSecret, guardCode).GetEmailCodeAsync("a***@example.com", previousWasIncorrect));

        Assert.Equal("Steam Guard email code required (sent to a***@example.com)", failure.Message);
    }

    [Fact]
    public async Task AcceptDeviceConfirmationAsync_WaitsForTheMobileApp()
    {
        Assert.True(await Authenticator(sharedSecret: null, guardCode: null).AcceptDeviceConfirmationAsync());
    }

    private SteamGuardAuthenticator Authenticator(string? sharedSecret, string? guardCode) =>
        new(sharedSecret, guardCode, _clock, Logger.None);
}
