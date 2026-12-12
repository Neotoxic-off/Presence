using Presence.Steam;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>Why a free license was refused, in words the owner can act on.</summary>
public sealed class FreeLicenseOutcomeTests
{
    [Theory]
    [InlineData(EResult.OK, "Steam granted nothing — claim it from the store page")]
    [InlineData(EResult.AccessDenied, "not free on demand — claim it from the store page")]
    [InlineData(EResult.InvalidState, "not free on demand — claim it from the store page")]
    [InlineData(EResult.Invalid, "not free on demand — claim it from the store page")]
    [InlineData(EResult.Fail, "not free on demand — claim it from the store page")]
    [InlineData(EResult.RateLimitExceeded, "rate limited by Steam, retry in a minute")]
    [InlineData(EResult.Timeout, "Steam did not answer in time")]
    [InlineData(EResult.Busy, "Busy")]
    public void Describe_GivesAPlainReason(EResult result, string expected) =>
        Assert.Equal(expected, FreeLicenseOutcome.Describe(result));

    [Theory]
    [InlineData(2, new string[0], "Added 2 game(s)")]
    [InlineData(1, new[] { "A — x", "B — y" }, "Added 1 game(s); skipped A — x; B — y")]
    [InlineData(0, new[] { "A — x" }, "Nothing added — A — x")]
    public void Summary_SaysWhatWasAddedAndWhatWasSkipped(int granted, string[] failures, string expected) =>
        Assert.Equal(expected, FreeLicenseOutcome.Summary(granted, failures));

    [Fact]
    public void Result_CountsOnlyVerifiedAppsAsGrantedAndListsTheRestWithTheirReason()
    {
        LicenseClaimReport report = new(
            [10u],
            [100u],
            [20u],
            new Dictionary<uint, string> { [30] = VerifiedLicenseClaimer.NotInLibraryReason });

        FreeLicenseResult result = FreeLicenseOutcome.Result(report, appId => $"G{appId}");

        Assert.True(result.Ok);
        Assert.Equal([10u], result.Granted);
        Assert.Equal([20u], result.AlreadyOwned);
        Assert.Equal([30u], result.Ungranted);
        Assert.Equal(
            "Added 1 game(s); skipped G20 — Already in the library; G30 — Steam said granted but it is not in the library",
            result.Message);
    }

    [Theory]
    [InlineData(new uint[0], true)]
    [InlineData(new uint[] { 30 }, false)]
    public void Result_WithNothingAdded_IsOkOnlyWhenNothingFailed(uint[] failed, bool expected)
    {
        LicenseClaimReport report = new([], [], [20u], failed.ToDictionary(appId => appId, _ => "refused"));

        Assert.Equal(expected, FreeLicenseOutcome.Result(report, appId => $"G{appId}").Ok);
    }
}
