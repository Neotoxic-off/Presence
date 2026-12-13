using System.Text.Json.Serialization;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Steam.Activity;

/// <summary>What Steam did with one key.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<KeyOutcome>))]
internal enum KeyOutcome
{
    [JsonStringEnumMemberName("activated")]
    Activated,

    [JsonStringEnumMemberName("owned")]
    Owned,

    [JsonStringEnumMemberName("invalid")]
    Invalid,

    /// <summary>A real key, already redeemed by an account.</summary>
    [JsonStringEnumMemberName("used")]
    Used,

    [JsonStringEnumMemberName("region-locked")]
    RegionLocked,

    [JsonStringEnumMemberName("rate-limited")]
    RateLimited,

    [JsonStringEnumMemberName("failed")]
    Failed,

    /// <summary>Not sent: an earlier key tripped the failure cap.</summary>
    [JsonStringEnumMemberName("skipped")]
    Skipped,
}

/// <summary>Steam's answer to one key: the call result and, when it answered, the receipt.</summary>
internal sealed record KeyReply(EResult Result, CStore_RegisterCDKey_Response? Body);

/// <summary>One key of a redeem request: masked key, outcome, the games on its receipt and, for a failure, Steam's reason.</summary>
internal sealed record KeyResult(string Key, KeyOutcome Outcome, IReadOnlyList<string> Items, string? Detail);

/// <summary>Maps Steam's purchase result codes to <see cref="KeyOutcome"/>.</summary>
internal static class KeyOutcomes
{
    public static KeyResult ResultOf(string maskedKey, KeyReply reply)
    {
        var detail = (EPurchaseResultDetail)(reply.Body?.purchase_result_details ?? 0);
        KeyOutcome outcome = OutcomeOf(reply.Result, detail);
        string? reason = outcome != KeyOutcome.Failed ? null
            : detail != EPurchaseResultDetail.NoDetail ? detail.ToString()
            : reply.Result.ToString();

        return new KeyResult(maskedKey, outcome, ItemsOf(reply.Body), reason);
    }

    public static KeyOutcome OutcomeOf(EResult result, EPurchaseResultDetail detail) => detail switch
    {
        EPurchaseResultDetail.NoDetail when result == EResult.OK => KeyOutcome.Activated,
        EPurchaseResultDetail.NoDetail when result == EResult.RateLimitExceeded => KeyOutcome.RateLimited,
        EPurchaseResultDetail.AlreadyPurchased => KeyOutcome.Owned,
        EPurchaseResultDetail.BadActivationCode => KeyOutcome.Invalid,
        EPurchaseResultDetail.DuplicateActivationCode => KeyOutcome.Used,
        EPurchaseResultDetail.RestrictedCountry or EPurchaseResultDetail.RegionNotSupported => KeyOutcome.RegionLocked,
        EPurchaseResultDetail.RateLimited => KeyOutcome.RateLimited,
        _ => KeyOutcome.Failed,
    };

    /// <summary>Plain-text label of an outcome, for the activity log.</summary>
    public static string Describe(KeyOutcome outcome) => outcome switch
    {
        KeyOutcome.Activated => "activated",
        KeyOutcome.Owned => "already owned",
        KeyOutcome.Invalid => "invalid key",
        KeyOutcome.Used => "key already used",
        KeyOutcome.RegionLocked => "region locked",
        KeyOutcome.RateLimited => "rate limited by Steam",
        KeyOutcome.Skipped => "not sent",
        _ => "failed",
    };

    private static List<string> ItemsOf(CStore_RegisterCDKey_Response? body) =>
        body?.purchase_receipt_info?.line_items
            .Select(item => item.line_item_description is { Length: > 0 } name ? name : $"Package {item.packageid}")
            .ToList()
        ?? [];
}
