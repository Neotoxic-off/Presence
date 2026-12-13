using System.Text;
using System.Threading.RateLimiting;
using SteamKit2.Internal;

namespace Presence.Steam.Insights;

/// <summary>Who can see each part of the profile: public, friends, private or unknown.</summary>
internal sealed record ProfilePrivacy(
    string Profile,
    string Inventory,
    string Gifts,
    string OwnedGames,
    string Playtime,
    string Friends);

/// <summary>The profile name and privacy; privacy is null when Steam did not answer.</summary>
internal sealed record ProfileReport(string? PersonaName, ProfilePrivacy? Privacy);

/// <summary>
/// The profile as Presence can manage it: the name is changed over the CM
/// session; privacy is read only, because Steam's privacy form also resets the
/// comment permission, which no call reads back.
/// </summary>
internal static class AccountProfile
{
    /// <summary>Steam's limit on a profile name.</summary>
    public const int MaxNameLength = 32;

    public const string NameError = "name must be 1-32 characters, with no control characters";

    /// <summary>The trimmed name, or null when Steam would refuse it or it carries control characters.</summary>
    public static string? ValidName(string? name)
    {
        string trimmed = name?.Trim() ?? string.Empty;
        int length = trimmed.EnumerateRunes().Count();

        return length is > 0 and <= MaxNameLength && !trimmed.EnumerateRunes().Any(Rune.IsControl)
            ? trimmed
            : null;
    }

    public static ProfilePrivacy PrivacyOf(CPrivacySettings settings) => new(
        LevelOf(settings.privacy_state),
        LevelOf(settings.privacy_state_inventory),
        LevelOf(settings.privacy_state_gifts),
        LevelOf(settings.privacy_state_ownedgames),
        LevelOf(settings.privacy_state_playtime),
        LevelOf(settings.privacy_state_friendslist));

    /// <summary>Steam's privacy states: 1 private, 2 friends only, 3 public.</summary>
    public static string LevelOf(int state) => state switch
    {
        1 => "private",
        2 => "friends",
        3 => "public",
        _ => "unknown",
    };
}

/// <summary>
/// Profile edits allowed per account: <see cref="PermitsPerWindow"/> every
/// <see cref="Window"/>, so a stuck button or a script cannot spam Steam.
/// </summary>
internal sealed class ProfileEdits : IDisposable
{
    public const int PermitsPerWindow = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(
        username => RateLimitPartition.GetFixedWindowLimiter(
            username.ToUpperInvariant(),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = PermitsPerWindow, Window = Window, QueueLimit = 0 }));

    public bool TryAcquire(string username)
    {
        using RateLimitLease lease = _limiter.AttemptAcquire(username);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}
