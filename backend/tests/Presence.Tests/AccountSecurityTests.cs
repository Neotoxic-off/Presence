using Presence.Steam.Insights;
using SteamKit2;
using SteamKit2.Internal;
using Xunit;
using RefreshTokenDescription = SteamKit2.Internal.CAuthentication_RefreshToken_Enumerate_Response.RefreshTokenDescription;
using TokenUsageEvent = SteamKit2.Internal.CAuthentication_RefreshToken_Enumerate_Response.TokenUsageEvent;

namespace Presence.Tests;

/// <summary>Steam Guard state, sign-in mapping, revoke safety and new sign-in detection.</summary>
public sealed class AccountSecurityTests
{
    private readonly FakeLiveAccount _account = new();

    [Theory]
    [InlineData(true, true, "mobile")]
    [InlineData(true, false, "email")]
    [InlineData(false, false, "none")]
    public void SteamGuardOf_Details_NamesTheMethod(bool steamGuard, bool twoFactor, string expected) =>
        Assert.Equal(expected, AccountSecurity.SteamGuardOf(new CCredentials_GetSteamGuardDetails_Response
        {
            is_steamguard_enabled = steamGuard,
            is_twofactor_enabled = twoFactor,
        }));

    [Theory]
    [InlineData(1u, "mobile")]
    [InlineData(0u, "unknown")]
    public void SteamGuardOf_TwoFactorStatus_TellsOnlyTheAuthenticatorApart(uint state, string expected) =>
        Assert.Equal(expected, AccountSecurity.SteamGuardOf(new CTwoFactor_Status_Response { state = state }));

    [Fact]
    public async Task ReadAsync_WithoutDetails_FallsBackToTheTwoFactorStatus()
    {
        _account.Tokens = FakeLiveAccount.TokensOf(presence: 1, 1);
        _account.TwoFactor = new CTwoFactor_Status_Response { state = 1 };

        SecurityReport? report = await AccountSecurity.ReadAsync(_account);

        Assert.Equal("mobile", report?.SteamGuard);
    }

    [Fact]
    public async Task ReadAsync_NothingAnswers_ReportsUnknownGuard()
    {
        _account.Tokens = FakeLiveAccount.TokensOf(presence: 1, 1);

        SecurityReport? report = await AccountSecurity.ReadAsync(_account);

        Assert.Equal("unknown", report?.SteamGuard);
    }

    [Theory]
    [InlineData(EAuthTokenPlatformType.k_EAuthTokenPlatformType_SteamClient, "Steam client")]
    [InlineData(EAuthTokenPlatformType.k_EAuthTokenPlatformType_WebBrowser, "Web browser")]
    [InlineData(EAuthTokenPlatformType.k_EAuthTokenPlatformType_MobileApp, "Steam mobile app")]
    [InlineData(EAuthTokenPlatformType.k_EAuthTokenPlatformType_Unknown, "Unknown device")]
    public void PlatformOf_IsReadable(EAuthTokenPlatformType platform, string expected) =>
        Assert.Equal(expected, AccountSecurity.PlatformOf(platform));

    [Fact]
    public void SessionOf_MapsDeviceLastSeenAndLocation()
    {
        RefreshTokenDescription token = new()
        {
            token_id = 12,
            token_description = "DESKTOP-1",
            platform_type = EAuthTokenPlatformType.k_EAuthTokenPlatformType_SteamClient,
            time_updated = 100,
            last_seen = new TokenUsageEvent { time = 1_765_000_000, city = "Lyon", state = string.Empty, country = "FR" },
        };

        SignInSession session = AccountSecurity.SessionOf(token, presenceTokenId: 12);

        Assert.Equal(
            new SignInSession("12", "DESKTOP-1", "Steam client", "2025-12-06T05:46:40.0000000+00:00", "Lyon, FR", true),
            session);
    }

    [Fact]
    public void SessionOf_WithoutNameOrUsage_FallsBackToPlatformAndNulls()
    {
        RefreshTokenDescription token = new() { token_id = 3, platform_type = EAuthTokenPlatformType.k_EAuthTokenPlatformType_MobileApp };

        SignInSession session = AccountSecurity.SessionOf(token, presenceTokenId: 9);

        Assert.Equal(new SignInSession("3", "Steam mobile app", "Steam mobile app", null, null, false), session);
    }

    [Theory]
    [InlineData("not-a-number", nameof(RevokeOutcome.UnknownSession))]
    [InlineData("-8", nameof(RevokeOutcome.UnknownSession))]
    [InlineData("8", nameof(RevokeOutcome.PresenceSession))]
    public async Task RevokeAsync_PresenceTokenUnknown_RefusesEverySession(string id, string expected)
    {
        _account.Tokens = FakeLiveAccount.TokensOf(presence: 0, 7, 8);

        RevokeOutcome outcome = await AccountSecurity.RevokeAsync(_account, id);

        Assert.Equal(expected, outcome.ToString());
        Assert.Empty(_account.Revoked);
    }

    [Fact]
    public async Task RevokeAsync_SteamRefuses_Fails()
    {
        _account.Tokens = FakeLiveAccount.TokensOf(presence: 7, 7, 8);
        _account.RevokeResult = EResult.AccessDenied;

        Assert.Equal(RevokeOutcome.Failed, await AccountSecurity.RevokeAsync(_account, "8"));
    }

    [Fact]
    public async Task RevokeAsync_SteamSilent_Fails() =>
        Assert.Equal(RevokeOutcome.Failed, await AccountSecurity.RevokeAsync(_account, "8"));

    [Fact]
    public void NewSignIns_FirstCheck_IsOnlyTheBaseline() =>
        Assert.Empty(AccountSecurity.NewSignIns(null, FakeLiveAccount.TokensOf(presence: 7, 7, 8)));

    [Fact]
    public void NewSignIns_ReportsUnseenTokensButNeverPresenceOwn()
    {
        IReadOnlyList<SignInSession> added = AccountSecurity.NewSignIns(
            new HashSet<ulong> { 8 },
            FakeLiveAccount.TokensOf(presence: 7, 7, 8, 9));

        Assert.Equal(["9"], added.Select(session => session.Id));
    }

    [Theory]
    [InlineData("Lyon, FR", "New sign-in — Phone (Lyon, FR)")]
    [InlineData(null, "New sign-in — Phone (Steam mobile app)")]
    public void NewSignInMessage_NamesDeviceAndPlaceOrPlatform(string? location, string expected) =>
        Assert.Equal(
            expected,
            AccountSecurity.NewSignInMessage(new SignInSession("1", "Phone", "Steam mobile app", null, location, false)));

    [Fact]
    public void SignInFields_WithAKnownPlace_ShowsDeviceTypeAndLocation() =>
        Assert.Equal(
            [("Device", "Phone"), ("Type", "Steam mobile app"), ("Location", "Lyon, FR")],
            AccountSecurity.SignInFields(new SignInSession("1", "Phone", "Steam mobile app", null, "Lyon, FR", false)));
}
