using Presence.Accounts;
using Presence.Steam;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>What a live session decides on Steam's answers: retry, back off, notify or stay quiet.</summary>
public sealed class SessionRulesTests
{
    private static readonly DateTimeOffset Now = ManualClock.Start;

    [Theory]
    [InlineData(EResult.InvalidPassword, true)]
    [InlineData(EResult.AccessDenied, true)]
    [InlineData(EResult.Expired, true)]
    [InlineData(EResult.ServiceUnavailable, false)]
    [InlineData(EResult.OK, false)]
    public void IsTokenRejected_OnlyForResultsThatKillTheToken(EResult result, bool expected) =>
        Assert.Equal(expected, SessionRules.IsTokenRejected(result));

    [Theory]
    [InlineData(EResult.ServiceUnavailable, true)]
    [InlineData(EResult.Busy, true)]
    [InlineData(EResult.TryAnotherCM, true)]
    [InlineData(EResult.Timeout, true)]
    [InlineData(EResult.InvalidPassword, false)]
    [InlineData(EResult.LoggedInElsewhere, false)]
    [InlineData(EResult.OK, false)]
    public void IsSteamUnavailable_OnlyWhenSteamDidNotAnswer(EResult result, bool expected) =>
        Assert.Equal(expected, SessionRules.IsSteamUnavailable(result));

    [Theory]
    [InlineData(EResult.ServiceUnavailable, "Steam unavailable: ServiceUnavailable, retrying")]
    [InlineData(EResult.LoggedInElsewhere, null)]
    [InlineData(EResult.Revoked, "Logged off: Revoked")]
    public void LoggedOffError_SaysWhenSteamIsDown_AndHidesConflicts(EResult result, string? expected) =>
        Assert.Equal(expected, SessionRules.LoggedOffError(result));

    [Theory]
    [InlineData(EResult.LoggedInElsewhere, true)]
    [InlineData(EResult.LogonSessionReplaced, true)]
    [InlineData(EResult.ServiceUnavailable, false)]
    public void IsSessionConflict_OnlyWhenTheAccountIsUsedElsewhere(EResult result, bool expected) =>
        Assert.Equal(expected, SessionRules.IsSessionConflict(result));

    [Theory]
    [InlineData(15 * 60, false)]
    [InlineData((15 * 60) + 1, true)]
    public void StartsNewConflictEpisode_AfterMoreThanFifteenStableMinutes(int secondsSinceLogon, bool expected) =>
        Assert.Equal(
            expected,
            SessionRules.StartsNewConflictEpisode(Now - TimeSpan.FromSeconds(secondsSinceLogon), Now));

    [Theory]
    [InlineData(89, false)]
    [InlineData(90, true)]
    public void IsRecoveryStable_AfterNinetySecondsInGame(int secondsInGame, bool expected) =>
        Assert.Equal(expected, SessionRules.IsRecoveryStable(Now - TimeSpan.FromSeconds(secondsInGame), Now));

    [Theory]
    [InlineData(15, 1, 15)]
    [InlineData(15, 2, 30)]
    [InlineData(15, 3, 60)]
    [InlineData(15, 6, 300)]
    [InlineData(15, 20, 300)]
    public void ReconnectDelay_TransientFailure_DoublesUpToFiveMinutes(int baseSeconds, int attempt, int expectedSeconds) =>
        Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            SessionRules.ReconnectDelay(TimeSpan.FromSeconds(baseSeconds), ReconnectReason.Transient, attempt));

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, true)]
    public void EndsSession_UnlessSteamDroppedItOrItLogsOnAgainWithARenewedToken(
        bool userInitiated, bool stopping, bool logOnAgain, bool expected) =>
        Assert.Equal(expected, SessionRules.EndsSession(userInitiated, stopping, logOnAgain));

    [Theory]
    [InlineData(15, 300)]
    [InlineData(600, 600)]
    public void ReconnectDelay_SessionConflict_WaitsAtLeastFiveMinutes(int baseSeconds, int expectedSeconds) =>
        Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            SessionRules.ReconnectDelay(TimeSpan.FromSeconds(baseSeconds), ReconnectReason.SessionConflict, attempt: 1));

    [Theory]
    [InlineData(EResult.RateLimitExceeded, true)]
    [InlineData(EResult.AccountLoginDeniedThrottle, true)]
    [InlineData(EResult.ServiceUnavailable, false)]
    [InlineData(EResult.InvalidPassword, false)]
    [InlineData(EResult.OK, false)]
    public void IsLogonThrottled_OnlyWhenSteamLimitsLogons(EResult result, bool expected) =>
        Assert.Equal(expected, SessionRules.IsLogonThrottled(result));

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void ReconnectDelay_LogonThrottled_WaitsThirtyMinutesWhateverTheAttempt(int attempt) =>
        Assert.Equal(
            TimeSpan.FromMinutes(30),
            SessionRules.ReconnectDelay(TimeSpan.FromSeconds(15), ReconnectReason.LogonThrottled, attempt));

    [Theory]
    [InlineData(nameof(ReconnectReason.Transient), 8)]
    [InlineData(nameof(ReconnectReason.SessionConflict), 8)]
    [InlineData(nameof(ReconnectReason.LogonThrottled), 30 * 60)]
    public void MaxJitter_SpreadsThrottledAccountsOverHalfAnHour(string reason, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), SessionRules.MaxJitter(Enum.Parse<ReconnectReason>(reason)));

    [Theory]
    [InlineData(0, EPersonaState.Online)]
    [InlineData(67, EPersonaState.Online)]
    [InlineData(68, EPersonaState.Away)]
    [InlineData(89, EPersonaState.Away)]
    [InlineData(90, EPersonaState.Snooze)]
    [InlineData(99, EPersonaState.Snooze)]
    public void PersonaForRoll_IsMostlyOnlineSometimesAwayRarelySnooze(int roll, EPersonaState expected) =>
        Assert.Equal(expected, SessionRules.PersonaForRoll(roll));

    [Theory]
    [InlineData(nameof(OnlineStatus.Auto), null)]
    [InlineData(nameof(OnlineStatus.Online), EPersonaState.Online)]
    [InlineData(nameof(OnlineStatus.Away), EPersonaState.Away)]
    [InlineData(nameof(OnlineStatus.Invisible), EPersonaState.Invisible)]
    [InlineData(nameof(OnlineStatus.Offline), EPersonaState.Offline)]
    public void PinnedPersona_PinsEveryStatusButAuto(string status, EPersonaState? expected) =>
        Assert.Equal(expected, SessionRules.PinnedPersona(Enum.Parse<OnlineStatus>(status)));
}
