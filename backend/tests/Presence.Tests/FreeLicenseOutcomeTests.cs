using Presence.Steam;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>Why a free license was refused, in words the owner can act on.</summary>
public sealed class FreeLicenseOutcomeTests
{
    [Theory]
    [InlineData(EResult.OK, "already on the account, or claimable only from the store page")]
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
}
