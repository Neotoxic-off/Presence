using System.Text.Json.Serialization;

namespace Presence.Accounts;

/// <summary>
/// The Steam online state an account shows while it plays. The game is
/// announced whatever the status.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<OnlineStatus>))]
internal enum OnlineStatus
{
    /// <summary>The behaviour schedule picks it: mostly Online, sometimes Away or Snooze.</summary>
    [JsonStringEnumMemberName("auto")]
    Auto,

    [JsonStringEnumMemberName("online")]
    Online,

    [JsonStringEnumMemberName("away")]
    Away,

    [JsonStringEnumMemberName("invisible")]
    Invisible,

    [JsonStringEnumMemberName("offline")]
    Offline,
}
