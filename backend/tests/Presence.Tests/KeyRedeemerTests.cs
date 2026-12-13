using Presence.Notifications;
using Presence.Steam.Activity;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Steam locks an account out of activations after too many bad keys: the
/// redeemer must stop first, and never leak a whole key.
/// </summary>
public sealed class KeyRedeemerTests
{
    private static readonly string[] FiveKeys =
        ["AAAAA-BBBBB-00001", "AAAAA-BBBBB-00002", "AAAAA-BBBBB-00003", "AAAAA-BBBBB-00004", "AAAAA-BBBBB-00005"];

    private readonly ManualClock _clock = new();
    private readonly FakeAccountActivity _alice = new();
    private readonly KeyRedeemer _redeemer;

    public KeyRedeemerTests() => _redeemer = new KeyRedeemer(_clock);

    private void Answer(params KeyReply[] replies)
    {
        foreach (KeyReply reply in replies)
        {
            _alice.Replies.Enqueue(reply);
        }
    }

    private static KeyReply Invalid => FakeAccountActivity.Failed(EPurchaseResultDetail.BadActivationCode);

    [Fact]
    public async Task RedeemAsync_ThreeFailuresInARow_SkipsTheRestAndCoolsDownForAnHour()
    {
        Answer(Invalid, Invalid, Invalid);

        KeyRedeemReport report = await _redeemer.RedeemAsync(_alice, FiveKeys);

        Assert.Equal(KeyRedeemStatus.Done, report.Status);
        Assert.Equal(
            [KeyOutcome.Invalid, KeyOutcome.Invalid, KeyOutcome.Invalid, KeyOutcome.Skipped, KeyOutcome.Skipped],
            report.Results.Select(result => result.Outcome));
        Assert.Equal(3, _alice.SentKeys.Count);
        Assert.Equal(_clock.Now + KeyRedeemer.Cooldown, report.CooldownUntil);
    }

    [Fact]
    public async Task RedeemAsync_DuringTheCooldown_SendsNothing()
    {
        Answer(Invalid, Invalid, Invalid);
        await _redeemer.RedeemAsync(_alice, FiveKeys);
        _clock.Advance(KeyRedeemer.Cooldown - TimeSpan.FromSeconds(1));

        KeyRedeemReport report = await _redeemer.RedeemAsync(_alice, FiveKeys[..1]);

        Assert.Equal(KeyRedeemStatus.CoolingDown, report.Status);
        Assert.Empty(report.Results);
        Assert.Equal(3, _alice.SentKeys.Count);
    }

    [Fact]
    public async Task RedeemAsync_OnceTheCooldownEnds_SendsAgain()
    {
        Answer(Invalid, Invalid, Invalid);
        await _redeemer.RedeemAsync(_alice, FiveKeys);
        _clock.Advance(KeyRedeemer.Cooldown);

        KeyRedeemReport report = await _redeemer.RedeemAsync(_alice, FiveKeys[..1]);

        Assert.Equal(KeyRedeemStatus.Done, report.Status);
        Assert.Equal(KeyOutcome.Activated, Assert.Single(report.Results).Outcome);
        Assert.Null(report.CooldownUntil);
    }

    [Fact]
    public async Task RedeemAsync_AnActivationBetweenFailures_ResetsTheCount()
    {
        Answer(Invalid, Invalid, FakeAccountActivity.Activated("Portal 2"), Invalid, Invalid);

        KeyRedeemReport report = await _redeemer.RedeemAsync(_alice, FiveKeys);

        Assert.DoesNotContain(report.Results, result => result.Outcome == KeyOutcome.Skipped);
        Assert.Null(report.CooldownUntil);
    }

    [Fact]
    public async Task RedeemAsync_FailuresAcrossRequests_Accumulate()
    {
        Answer(Invalid, Invalid, FakeAccountActivity.Failed(EPurchaseResultDetail.AlreadyPurchased));
        await _redeemer.RedeemAsync(_alice, FiveKeys[..2]);

        KeyRedeemReport report = await _redeemer.RedeemAsync(_alice, FiveKeys[2..4]);

        Assert.Equal([KeyOutcome.Owned, KeyOutcome.Skipped], report.Results.Select(result => result.Outcome));
        Assert.NotNull(report.CooldownUntil);
    }

    [Fact]
    public async Task RedeemAsync_RateLimited_StopsAtOnce()
    {
        Answer(FakeAccountActivity.Failed(EPurchaseResultDetail.RateLimited));

        KeyRedeemReport report = await _redeemer.RedeemAsync(_alice, FiveKeys[..2]);

        Assert.Equal([KeyOutcome.RateLimited, KeyOutcome.Skipped], report.Results.Select(result => result.Outcome));
        Assert.Equal(_clock.Now + KeyRedeemer.Cooldown, report.CooldownUntil);
    }

    [Fact]
    public async Task RedeemAsync_CooldownOfOneAccount_LeavesTheOthersAlone()
    {
        Answer(Invalid, Invalid, Invalid);
        await _redeemer.RedeemAsync(_alice, FiveKeys);

        KeyRedeemReport report = await _redeemer.RedeemAsync(new FakeAccountActivity("bob"), FiveKeys[..1]);

        Assert.Equal(KeyRedeemStatus.Done, report.Status);
    }

    [Fact]
    public async Task RedeemAsync_WhileAnotherRequestRuns_ReturnsBusy()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _alice.Gate = () => release.Task;
        Task<KeyRedeemReport> first = _redeemer.RedeemAsync(_alice, FiveKeys[..1]);

        KeyRedeemReport second = await _redeemer.RedeemAsync(_alice, FiveKeys[1..2]);
        release.SetResult();

        Assert.Equal(KeyRedeemStatus.Busy, second.Status);
        Assert.Equal(KeyRedeemStatus.Done, (await first).Status);
        Assert.Equal([FiveKeys[0]], _alice.SentKeys);
    }

    [Fact]
    public async Task RedeemAsync_WithActivations_NotifiesOnceWithTheirGames()
    {
        Answer(FakeAccountActivity.Activated("Portal 2"), Invalid, FakeAccountActivity.Activated("Hades", "Hades OST"));

        await _redeemer.RedeemAsync(_alice, FiveKeys[..3]);

        (string title, string description, uint color, IReadOnlyList<(string Name, string Value)>? fields) =
            Assert.Single(_alice.Notifications);
        Assert.Equal("Keys activated", title);
        Assert.Equal("2 keys activated on Steam.", description);
        Assert.Equal(DiscordNotifier.Green, color);
        Assert.Equal([("Games", "Portal 2\nHades\nHades OST")], fields);
    }

    [Fact]
    public async Task RedeemAsync_OneActivationOfManyGames_ListsFifteenAndCountsTheRest()
    {
        Answer(FakeAccountActivity.Activated([.. Enumerable.Range(1, 17).Select(number => $"Game {number}")]));

        await _redeemer.RedeemAsync(_alice, FiveKeys[..1]);

        (string title, string description, _, IReadOnlyList<(string Name, string Value)>? fields) = Assert.Single(_alice.Notifications);
        Assert.Equal("Key activated", title);
        Assert.Equal("1 key activated on Steam.", description);
        Assert.EndsWith("Game 15\n+2 more", Assert.Single(fields ?? []).Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedeemAsync_WithoutActivation_DoesNotNotify()
    {
        Answer(Invalid);

        await _redeemer.RedeemAsync(_alice, FiveKeys[..1]);

        Assert.Empty(_alice.Notifications);
    }

    [Fact]
    public async Task RedeemAsync_ActivityLog_HoldsOnlyMaskedKeys()
    {
        Answer(FakeAccountActivity.Activated("Portal 2"), Invalid, Invalid, Invalid);

        KeyRedeemReport report = await _redeemer.RedeemAsync(_alice, FiveKeys);

        Assert.Equal(
            [
                (NotificationFeed.Success, "Key ************00001: activated"),
                (NotificationFeed.Warning, "Key ************00002: invalid key"),
                (NotificationFeed.Warning, "Key ************00003: invalid key"),
                (NotificationFeed.Warning, "Key ************00004: invalid key"),
                (NotificationFeed.Warning, "Key activation paused until 13:00 UTC after too many failed keys"),
            ],
            _alice.Events);
        Assert.All(report.Results, result => Assert.StartsWith("************", result.Key, StringComparison.Ordinal));
    }
}
