using Presence.Steam.Activity;
using SteamKit2;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

public sealed class KeyOutcomesTests
{
    [Theory]
    [InlineData(EResult.OK, EPurchaseResultDetail.NoDetail, "Activated")]
    [InlineData(EResult.Fail, EPurchaseResultDetail.AlreadyPurchased, "Owned")]
    [InlineData(EResult.Fail, EPurchaseResultDetail.BadActivationCode, "Invalid")]
    [InlineData(EResult.Fail, EPurchaseResultDetail.DuplicateActivationCode, "Used")]
    [InlineData(EResult.Fail, EPurchaseResultDetail.RestrictedCountry, "RegionLocked")]
    [InlineData(EResult.Fail, EPurchaseResultDetail.RegionNotSupported, "RegionLocked")]
    [InlineData(EResult.Fail, EPurchaseResultDetail.RateLimited, "RateLimited")]
    [InlineData(EResult.RateLimitExceeded, EPurchaseResultDetail.NoDetail, "RateLimited")]
    [InlineData(EResult.Fail, EPurchaseResultDetail.DoesNotOwnRequiredApp, "Failed")]
    [InlineData(EResult.Timeout, EPurchaseResultDetail.NoDetail, "Failed")]
    public void OutcomeOf_SteamResult_MapsToTheOutcome(EResult result, EPurchaseResultDetail detail, string expected) =>
        Assert.Equal(Enum.Parse<KeyOutcome>(expected), KeyOutcomes.OutcomeOf(result, detail));

    [Fact]
    public void ResultOf_Activation_ListsTheReceiptGamesWithAPackageFallback()
    {
        KeyReply reply = FakeAccountActivity.Activated("Portal 2", string.Empty);
        reply.Body?.purchase_receipt_info.line_items[1].packageid = 7;

        KeyResult result = KeyOutcomes.ResultOf("****CCCCC", reply);

        Assert.Equal(new KeyResult("****CCCCC", KeyOutcome.Activated, result.Items, null), result);
        Assert.Equal(["Portal 2", "Package 7"], result.Items);
    }

    [Theory]
    [InlineData(EResult.Fail, EPurchaseResultDetail.DoesNotOwnRequiredApp, "DoesNotOwnRequiredApp")]
    [InlineData(EResult.Timeout, EPurchaseResultDetail.NoDetail, "Timeout")]
    public void ResultOf_Failure_GivesSteamsReason(EResult result, EPurchaseResultDetail detail, string reason)
    {
        KeyReply reply = new(result, detail == EPurchaseResultDetail.NoDetail
            ? null
            : new CStore_RegisterCDKey_Response { purchase_result_details = (int)detail });

        KeyResult keyResult = KeyOutcomes.ResultOf("****CCCCC", reply);

        Assert.Equal(KeyOutcome.Failed, keyResult.Outcome);
        Assert.Equal(reason, keyResult.Detail);
        Assert.Empty(keyResult.Items);
    }

    [Theory]
    [InlineData("Activated", "activated")]
    [InlineData("Owned", "already owned")]
    [InlineData("Invalid", "invalid key")]
    [InlineData("Used", "key already used")]
    [InlineData("RegionLocked", "region locked")]
    [InlineData("RateLimited", "rate limited by Steam")]
    [InlineData("Skipped", "not sent")]
    [InlineData("Failed", "failed")]
    public void Describe_Outcome_IsAPlainLabel(string outcome, string label) =>
        Assert.Equal(label, KeyOutcomes.Describe(Enum.Parse<KeyOutcome>(outcome)));
}
