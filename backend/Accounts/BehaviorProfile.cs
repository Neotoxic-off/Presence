using System.Text.Json.Serialization;

namespace Presence.Accounts;

/// <summary>
/// Preset play-schedule personalities. All windows are deterministic per
/// account+day, so restarts never shift the schedule.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum BehaviorProfile
{
    /// <summary>Legacy behavior: HumanizeHoursPerDay drives the downtime.</summary>
    Custom,

    /// <summary>Normal person: ~8 h sleep, work block on weekdays, plays evenings + weekends (~5-8 h on weekdays, ~9-13 h on weekends).</summary>
    Human,

    /// <summary>Heavy gamer: sleeps late and short, only meal breaks (8 h+ in-game guaranteed, ~15 h typical).</summary>
    Nerd,

    /// <summary>Account shared by several people: near 24/7 with short scattered gaps (~20-21 h/day on average, some days lower).</summary>
    Shared,
}
