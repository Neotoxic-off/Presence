using System.Globalization;
using Presence.Steam;
using Serilog.Core;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Card farming takes over the announced games while drops remain and must
/// always hand them back: on the toggle, at zero drops, and never get stuck
/// on because of a slow page or an edit racing a badges read.
/// </summary>
public sealed class CardFarmerTests : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(5);

    private readonly FakeSession _session = new();
    private readonly CancellationTokenSource _run = new();
    private readonly List<TimeSpan> _waits = [];
    private int _stopAtWait = int.MaxValue;

    public void Dispose() => _run.Dispose();

    private CardFarmer NewFarmer() => new(_session, new Lock(), Delay, Logger.None);

    private async Task Delay(TimeSpan wait, CancellationToken token)
    {
        _waits.Add(wait);

        if (_waits.Count == _stopAtWait)
        {
            await _run.CancelAsync();
        }

        token.ThrowIfCancellationRequested();
    }

    private static string Page(params (uint AppId, int Drops, double Hours)[] games) =>
        "<script>g_steamID = \"1\";</script>" + string.Concat(games.Select(game =>
            $"<div class=\"badge_row_inner\"><div class=\"badge_title_stats_playtime\">&nbsp;{game.Hours.ToString(CultureInfo.InvariantCulture)} hrs on record</div>"
            + $"<span class=\"progress_info_bold\">{game.Drops} card drops remaining</span>"
            + $"<div id=\"card_drop_info_gamebadge_{game.AppId}_1_0\"></div></div>"));

    /// <summary>Games under the hours threshold: the phase that still idles several at once.</summary>
    private static (uint AppId, int Drops, double Hours)[] ManyGames(int count) =>
        Enumerable.Range(1, count).Select(id => ((uint)id, 1, 0.0)).ToArray();

    [Fact]
    public async Task Farming_selects_exactly_one_app()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5), (570, 1, 4))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal([440u], farmer.FarmApps);
        Assert.Equal([440u], Assert.Single(_session.Swaps));
    }

    [Fact]
    public async Task Badges_read_keeps_the_xp_and_card_sets_for_the_progress_view()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(
            "<div class=\"profile_xp_block_xp\">XP 900</div>"
            + BadgePageProgressTests.Row(440, "TF2", BadgePageProgressTests.Collected(2, 8))
            + Page((440, 3, 5))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal(900, farmer.Badges?.Xp);
        Assert.Equal(new CardSet(440, "TF2", 2, 8, false), Assert.Single(farmer.Badges?.CardSets ?? []));
    }

    [Fact]
    public async Task Farms_a_game_with_drops_and_reports_the_start()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5), (730, 0, 5), (570, 1, 5))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal([440u], farmer.FarmApps);
        Assert.Equal([440u], Assert.Single(_session.Swaps));
        Assert.True(Assert.Single(_session.Started));
        Assert.Equal([440u, 570u], farmer.CardDrops?.Select(game => game.AppId));
        Assert.Equal(FirstCheck, _waits[0]);
    }

    [Fact]
    public async Task A_game_at_zero_drops_hands_over_to_the_next_one_at_the_re_check()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 1, 5), (570, 2, 4))));
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 0, 6), (570, 2, 4))));
        _stopAtWait = 3;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal([[440u], [570u]], _session.Swaps);
        Assert.Equal([true, false], _session.Started);
        Assert.Equal([570u], farmer.FarmApps);
    }

    [Fact]
    public async Task A_custom_title_stays_next_to_the_one_farmed_game()
    {
        _session.HasCustomTitle = true;
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5), (570, 1, 4))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();
        await farmer.RunAsync(_run.Token);

        CMsgClientGamesPlayed body = GamePresenceAnnouncer.BuildGamesPlayed(farmer.FarmApps ?? [], "Idling");

        Assert.Equal("Idling", body.games_played[0].game_extra_info);
        Assert.Equal(440ul, Assert.Single(body.games_played.Skip(1)).game_id);
    }

    [Fact]
    public async Task Turning_off_clears_the_farmed_set_once()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();
        await farmer.RunAsync(_run.Token);

        bool wasFarming = farmer.TurnOff();

        Assert.True(wasFarming);
        Assert.Null(farmer.FarmApps);
        Assert.Null(farmer.CardDrops);
        Assert.False(farmer.TurnOff());
    }

    [Fact]
    public async Task Follow_TurnedOffWhileFarming_HandsTheGamesBackAndSaysItEndedARun()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();
        await farmer.RunAsync(_run.Token);

        FarmToggle toggle = farmer.Follow(enabled: false, _run.Token);

        Assert.Equal(new FarmToggle(OwnsAnnouncedSet: false, TurnedOff: true), toggle);
        Assert.Null(farmer.FarmApps);
    }

    [Fact]
    public void Follow_TurnedOffWhileNotFarming_EndsNoRun()
    {
        FarmToggle toggle = NewFarmer().Follow(enabled: false, _run.Token);

        Assert.Equal(new FarmToggle(OwnsAnnouncedSet: false, TurnedOff: false), toggle);
    }

    [Fact]
    public async Task Follow_OnWhileFarming_KeepsTheFarmedGames()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();
        await farmer.RunAsync(_run.Token);

        FarmToggle toggle = farmer.Follow(enabled: true, _run.Token);

        Assert.Equal(new FarmToggle(OwnsAnnouncedSet: true, TurnedOff: false), toggle);
        Assert.Equal([440u], farmer.FarmApps);
    }

    [Fact]
    public void Follow_OnWhileIdle_StartsTheLoopAndLeavesTheGamesToTheEdit()
    {
        _stopAtWait = 1;

        FarmToggle toggle = NewFarmer().Follow(enabled: true, _run.Token);

        Assert.Equal(new FarmToggle(OwnsAnnouncedSet: false, TurnedOff: false), toggle);
        Assert.Equal([FirstCheck], _waits);
    }

    [Fact]
    public async Task No_drop_left_ends_the_loop_and_hands_the_games_back()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 2, 5))));
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 0, 5))));
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.True(Assert.Single(_session.Done));
        Assert.True(farmer.IsDone);
        Assert.Null(farmer.FarmApps);
        Assert.NotNull(farmer.CardDrops);
        Assert.Empty(farmer.CardDrops);
        Assert.False(_run.IsCancellationRequested);
    }

    [Fact]
    public async Task Nothing_to_farm_from_the_start_is_done_without_a_farming_run()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page()));
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.False(Assert.Single(_session.Done));
        Assert.Empty(_session.Swaps);
    }

    [Fact]
    public async Task Toggle_going_off_during_the_read_leaves_the_announced_games_alone()
    {
        _session.Pages.Enqueue(() =>
        {
            _session.KeepFarming = false;
            return Task.FromResult<string?>(Page((440, 1, 5)));
        });
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Empty(_session.Swaps);
        Assert.Empty(_session.Started);
        Assert.Null(farmer.FarmApps);
        Assert.Null(farmer.CardDrops);
    }

    [Fact]
    public async Task A_timed_out_read_is_retried_later_instead_of_stopping()
    {
        _session.Pages.Enqueue(() => Task.FromException<string?>(new TaskCanceledException("HttpClient.Timeout")));
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 1, 5))));
        _stopAtWait = 3;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal(Retry, _waits[1]);
        Assert.Equal([440u], farmer.FarmApps);
    }

    [Fact]
    public async Task An_unreachable_page_is_retried_later()
    {
        _session.Pages.Enqueue(() => Task.FromException<string?>(new HttpRequestException("down")));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal([FirstCheck, Retry], _waits);
        Assert.Null(farmer.FarmApps);
    }

    [Theory]
    [InlineData(false, BadgePage.MaxFarmedApps)]
    [InlineData(true, BadgePage.MaxFarmedApps - 1)]
    public async Task A_custom_title_keeps_one_games_played_entry_free_while_building_hours(bool hasTitle, int expectedApps)
    {
        _session.HasCustomTitle = hasTitle;
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page(ManyGames(40))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal(expectedApps, farmer.FarmApps?.Count);
    }

    [Fact]
    public async Task FitTitle_drops_the_last_app_when_a_title_arrives_on_a_full_list()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page(ManyGames(40))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();
        await farmer.RunAsync(_run.Token);
        _session.HasCustomTitle = true;

        farmer.FitTitle();

        Assert.Equal(BadgePage.MaxFarmedApps - 1, farmer.FarmApps?.Count);
        Assert.Equal(BadgePage.MaxFarmedApps - 1, _session.Swaps[^1].Count);
    }

    [Fact]
    public async Task RunAsync_WhileALoopRuns_ReturnsAtOnce()
    {
        TaskCompletionSource firstWait = new();
        CardFarmer farmer = new(_session, new Lock(), (_, _) => firstWait.Task, Logger.None);
        Task running = farmer.RunAsync(_run.Token);

        Task second = farmer.RunAsync(_run.Token);

        Assert.True(second.IsCompletedSuccessfully);
        Assert.False(running.IsCompleted);
        await _run.CancelAsync();
        firstWait.SetCanceled(_run.Token);
        await running;
    }

    [Fact]
    public async Task RunAsync_WhenBadgesCannotBeRead_RetriesLaterWithoutReading()
    {
        _session.CanReadBadges = false;
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal([FirstCheck, Retry], _waits);
        Assert.Empty(_session.Swaps);
    }

    [Fact]
    public async Task RunAsync_WhenAPageComesBackEmpty_RetriesLater()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(null));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal([FirstCheck, Retry], _waits);
        Assert.Null(farmer.CardDrops);
    }

    [Fact]
    public async Task RunAsync_BadgesOnSeveralPages_ReadsEveryPageWithAPauseBetween()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(
            Page((440, 0, 5)) + "<a class=\"pagelink\" href=\"?p=2\">2</a>"));
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((570, 2, 5))));
        _stopAtWait = 3;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Equal(TimeSpan.FromSeconds(2), _waits[1]);
        Assert.Equal([570u], farmer.FarmApps);
    }

    [Fact]
    public async Task RunAsync_SameGameAtTheReCheck_DoesNotSwapAgain()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5))));
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 2, 5))));
        _stopAtWait = 3;
        CardFarmer farmer = NewFarmer();

        await farmer.RunAsync(_run.Token);

        Assert.Single(_session.Swaps);
        Assert.Equal(2, farmer.CardDrops?.Single().DropsRemaining);
    }

    [Fact]
    public async Task FitTitle_WhenTheListAlreadyFits_LeavesTheAnnouncedGamesAlone()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();
        await farmer.RunAsync(_run.Token);
        _session.HasCustomTitle = true;

        farmer.FitTitle();

        Assert.Single(_session.Swaps);
    }

    [Fact]
    public void FitTitle_WhenNotFarming_DoesNothing()
    {
        NewFarmer().FitTitle();

        Assert.Empty(_session.Swaps);
    }

    [Fact]
    public async Task RefreshAfterNewItemsAsync_WhileFarming_RereadsAtOnceAndGivesTheGamesThatDropped()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5), (570, 1, 5))));
        _stopAtWait = 2;
        CardFarmer farmer = NewFarmer();
        await farmer.RunAsync(_run.Token);
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 2, 5), (570, 1, 5))));

        IReadOnlyList<uint> dropped = await farmer.RefreshAfterNewItemsAsync(CancellationToken.None);

        Assert.Equal([440u], dropped);
        Assert.Equal(2, farmer.CardDrops?.First(game => game.AppId == 440).DropsRemaining);
        Assert.Empty(_session.Pages);
    }

    [Fact]
    public async Task RefreshAfterNewItemsAsync_WhenNotFarming_ReadsNothing()
    {
        _session.Pages.Enqueue(() => Task.FromResult<string?>(Page((440, 3, 5))));

        IReadOnlyList<uint> dropped = await NewFarmer().RefreshAfterNewItemsAsync(CancellationToken.None);

        Assert.Empty(dropped);
        Assert.Single(_session.Pages);
    }

    private sealed class FakeSession : ICardFarmSession
    {
        public Queue<Func<Task<string?>>> Pages { get; } = new();

        public List<IReadOnlyList<uint>> Swaps { get; } = [];

        public List<bool> Started { get; } = [];

        public List<bool> Done { get; } = [];

        public bool KeepFarming { get; set; } = true;

        public bool CanReadBadges { get; set; } = true;

        public bool HasCustomTitle { get; set; }

        public Task<string?> ReadBadgePageAsync(int page, CancellationToken cancellationToken) => Pages.Dequeue()();

        public void SwapAnnouncedApps(IReadOnlyList<uint> apps) => Swaps.Add(apps);

        public void OnFarming(IReadOnlyList<uint> apps, bool started) => Started.Add(started);

        public void OnFarmingDone(bool wasFarming) => Done.Add(wasFarming);
    }
}
