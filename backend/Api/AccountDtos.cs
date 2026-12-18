using System.Globalization;
using Presence.Accounts;
using Presence.Steam;
using Presence.Steam.Insights;

namespace Presence.Api;

internal sealed record AccountDto(
    string Username,
    string? PersonaName,
    string? PersonaState,
    uint AppId,
    IReadOnlyList<uint> ExtraAppIds,
    string? GameName,
    bool AutoStart,
    double HumanizeHours,
    string Profile,
    IReadOnlyDictionary<string, string>? RichPresence,
    double GoalHours,
    IReadOnlyDictionary<uint, double> GoalHoursByApp,
    bool ManuallyPaused,
    string Status,
    string? LastError,
    long EmulatedMinutes,
    long? SteamPlaytimeMinutes,
    IReadOnlyList<GamePlaytime> EmulatedByGame,
    IReadOnlyList<DailyPlaytime> Daily,
    ConnectionCounters Counters,
    string? PinnedAchievement,
    AchievementProgress? Achievements,
    string TokenState,
    long? TokenExpiresAt,
    string? CustomGameTitle,
    AccountHealth? Health,
    bool FarmCards,
    IReadOnlyList<CardDropGame>? CardDrops,
    OnlineStatus OnlineStatus,
    bool IncludeMessageText,
    // "Label: detail" of each account check to fix; the account page shows the whole checklist.
    // Sensitive like the checklist's details: a Visitor-scoped account list should leave it out.
    IReadOnlyList<string> ChecklistToFix,
    // App id → end of its refund window (bought in the last 14 days): idling it past 2 h ends the refund.
    IReadOnlyDictionary<string, DateTimeOffset> RefundableUntil)
{
    public static AccountDto From(AccountRecord account, AccountSnapshot snapshot) => new(
        account.Username,
        snapshot.PersonaName,
        snapshot.PersonaState,
        account.AppId,
        account.ExtraAppIds,
        account.GameName ?? snapshot.ResolvedGameName,
        account.AutoStart,
        account.HumanizeHoursPerDay,
        account.Profile.ToString(),
        account.RichPresence,
        account.GoalHours,
        account.GoalHoursByApp,
        snapshot.ManuallyPaused,
        snapshot.Status.ToString(),
        snapshot.LastError,
        snapshot.EmulatedMinutes,
        snapshot.SteamPlaytimeMinutes,
        snapshot.EmulatedByGame,
        snapshot.Daily,
        snapshot.Counters,
        account.PinnedAchievement,
        snapshot.Achievements,
        snapshot.Token.State,
        snapshot.Token.ExpiresAt,
        account.CustomGameTitle,
        snapshot.Health,
        account.FarmCards,
        snapshot.CardDrops,
        account.OnlineStatus,
        account.IncludeMessageText,
        AccountChecklist.ToFix(snapshot.Health),
        (snapshot.RefundableUntil ?? new Dictionary<uint, DateTimeOffset>())
            .ToDictionary(app => app.Key.ToString(CultureInfo.InvariantCulture), app => app.Value));
}

/// <summary>Pins the achievement to chase, or clears it when the name is empty.</summary>
internal sealed record PinAchievementRequest(string? ApiName);

/// <summary>Apps whose free license should be claimed; empty = the announced games.</summary>
internal sealed record FreeLicenseRequest(uint[]? AppIds);

/// <summary>
/// Achievement list for one account. <paramref name="Ready"/> is false while
/// the worker is stopped or still fetching, which is a normal state rather
/// than an error.
/// </summary>
internal sealed record AchievementListResponse(
    bool Ready,
    bool Connected,
    string? PinnedAchievement,
    IReadOnlyList<AchievementInfo> Achievements);

internal sealed record UpdateAccountRequest(
    uint? AppId,
    uint[]? ExtraAppIds,
    string? GameName,
    bool? AutoStart,
    double? HumanizeHours,
    string? Profile,
    Dictionary<string, string>? RichPresence,
    double? GoalHours,
    // Per-app goals in hours (app id → hours); replaces the whole map when sent.
    Dictionary<uint, double>? GoalHoursByApp,
    // Shown on the profile as the game played; empty string turns it off.
    string? CustomGameTitle = null,
    // Card-drop farming on/off; absent keeps the stored value.
    bool? FarmCards = null,
    // auto | online | away | invisible | offline; absent keeps the stored value.
    string? OnlineStatus = null,
    // Private-message pings quote the text; absent keeps the stored value.
    bool? IncludeMessageText = null);
