using System.Net;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Notifications;
using Presence.Stats;
using Presence.Steam;
using Serilog.Core;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The worker's behaviour that needs no Steam connection: live account edits,
/// manual pause, card-farming hand-offs and the goal check before connecting.
/// No test calls Steam: the session stays logged off throughout.
/// </summary>
public sealed class SteamPresenceWorkerTests : IDisposable
{
    private const string Webhook = "https://discord.com/api/webhooks/1/abc";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-worker-").FullName;
    private readonly ManualClock _clock = new();
    private readonly StubHttp _http = new(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
    private readonly FakeAnnouncer _announcer = new();
    private readonly PlaytimeStatsStore _stats;
    private readonly EventLog _events;

    public SteamPresenceWorkerTests()
    {
        _stats = new PlaytimeStatsStore(Path.Combine(_directory, "stats.json"), _clock, Logger.None);
        _events = new EventLog(Path.Combine(_directory, "events.json"), _clock, Logger.None);
        File.WriteAllText(
            Path.Combine(_directory, "gamenames.json"),
            """{"440":"Team Fortress 2","570":"Dota 2","730":"Counter-Strike 2"}""");
    }

    public void Dispose()
    {
        _stats.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static AccountRecord Account(uint appId = 440, params uint[] extraAppIds) =>
        new() { Username = "alice", AppId = appId, ExtraAppIds = extraAppIds };

    private SteamPresenceWorker NewWorker(AccountRecord account, string? webhook = null)
    {
        _announcer.AppIds = [account.AppId, .. account.ExtraAppIds];

        return new SteamPresenceWorker(
            account,
            TimeSpan.FromSeconds(15),
            new NoTokenStore(),
            _announcer,
            _stats,
            webhook is null ? TestNotifier.Silent(_directory) : TestNotifier.Create(_directory, _http, _clock, webhook),
            new GameNameResolver(Path.Combine(_directory, "gamenames.json"), _http.CreateClient(string.Empty), _clock, Logger.None),
            _events,
            new AchievementRates(_http, _clock, Logger.None),
            _clock,
            Logger.None);
    }

    private List<string> Events() => _events.GetRecent(50).Select(activity => activity.Message).ToList();

    /// <summary>Completes with the body of the first message posted to the webhook.</summary>
    private Task<string?> WebhookPostAsync()
    {
        TaskCompletionSource posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = _ =>
        {
            posted.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };

        return posted.Task
            .WaitAsync(TimeSpan.FromSeconds(10))
            .ContinueWith(
                _ => _http.Requests.First(request => request.Uri?.AbsoluteUri == Webhook).Body,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
    }

    [Fact]
    public async Task RunAsync_WhenEveryAppReachedItsGoal_StopsWithoutConnecting()
    {
        _stats.AddSeconds("alice", 440, 3600);
        SteamPresenceWorker worker = NewWorker(Account() with { GoalHours = 1 });

        await worker.RunAsync(CancellationToken.None);

        Assert.Equal(WorkerStatus.Stopped, worker.Status);
        Assert.Contains("All goals already reached — nothing to farm", Events());
        Assert.Empty(_announcer.SetAppsCalls);
    }

    [Fact]
    public void ApplyAccountUpdate_WithANewGame_SwapsTheAnnouncedAppsInPlace()
    {
        SteamPresenceWorker worker = NewWorker(Account());

        bool running = worker.ApplyAccountUpdate(Account(570));

        Assert.True(running);
        Assert.Equal([570u], Assert.Single(_announcer.SetAppsCalls));
        Assert.Contains("Now emulating Dota 2", Events());
        Assert.Equal(570u, worker.AppId);
    }

    [Fact]
    public void NewWorker_HandsTheAccountsOnlineStatusToTheAnnouncer()
    {
        NewWorker(Account() with { OnlineStatus = OnlineStatus.Invisible });

        Assert.Equal(OnlineStatus.Invisible, _announcer.OnlineStatus);
    }

    [Fact]
    public void ApplyAccountUpdate_WithANewOnlineStatus_KeepsTheGamesAndPassesTheStatusOn()
    {
        SteamPresenceWorker worker = NewWorker(Account());

        bool running = worker.ApplyAccountUpdate(Account() with { OnlineStatus = OnlineStatus.Away });

        Assert.True(running);
        Assert.Empty(_announcer.SetAppsCalls);
        Assert.Equal(OnlineStatus.Away, _announcer.OnlineStatus);
    }

    [Fact]
    public void ApplyAccountUpdate_WithTheSameGamesAndANewTitle_OnlyChangesTheTitle()
    {
        SteamPresenceWorker worker = NewWorker(Account());

        bool running = worker.ApplyAccountUpdate(Account() with { CustomGameTitle = "Idle" });

        Assert.True(running);
        Assert.Empty(_announcer.SetAppsCalls);
        Assert.Equal("Idle", _announcer.CustomTitle);
    }

    [Fact]
    public void ApplyAccountUpdate_LeavesOutGamesThatReachedTheirGoal()
    {
        _stats.AddSeconds("alice", 570, 3600);
        SteamPresenceWorker worker = NewWorker(Account());

        worker.ApplyAccountUpdate(
            Account(440, 570, 730) with { GoalHoursByApp = new Dictionary<uint, double> { [570] = 1 } });

        Assert.Equal([440u, 730u], Assert.Single(_announcer.SetAppsCalls));
    }

    [Fact]
    public void ApplyAccountUpdate_WhenNoGameIsLeft_StopsTheWorker()
    {
        SteamPresenceWorker worker = NewWorker(Account());

        bool running = worker.ApplyAccountUpdate(Account(0));

        Assert.False(running);
        Assert.Equal(WorkerStatus.Stopped, worker.Status);
        Assert.Contains("Game removed — presence stopped", Events());
    }

    [Fact]
    public void SetManualPause_PausesOnceThenResumes()
    {
        SteamPresenceWorker worker = NewWorker(Account());

        worker.SetManualPause(true);
        worker.SetManualPause(true);
        (WorkerStatus Status, bool Paused) paused = (worker.Status, worker.IsManuallyPaused);
        worker.SetManualPause(false);

        Assert.Equal((WorkerStatus.Paused, true), paused);
        Assert.False(worker.IsManuallyPaused);
        Assert.Equal(["Resumed manually", "Paused manually"], Events());
    }

    [Fact]
    public void SetManualPause_ResumeWithoutPause_DoesNothing()
    {
        SteamPresenceWorker worker = NewWorker(Account());

        worker.SetManualPause(false);

        Assert.Empty(Events());
    }

    [Theory]
    [InlineData(new uint[0], "No app requested")]
    [InlineData(new uint[] { 440 }, "Account is not logged on")]
    public async Task RequestFreeLicensesAsync_WithoutAppsOrLogon_GrantsNothing(uint[] appIds, string expected)
    {
        FreeLicenseResult result = await NewWorker(Account()).RequestFreeLicensesAsync(appIds);

        Assert.Equal((false, expected), (result.Ok, result.Message));
        Assert.Empty(result.Granted);
    }

    [Fact]
    public void SwapAnnouncedApps_AnnouncesTheFarmedGames()
    {
        ICardFarmSession session = NewWorker(Account());

        session.SwapAnnouncedApps([730, 570]);

        Assert.Equal([730u, 570u], Assert.Single(_announcer.SetAppsCalls));
    }

    [Fact]
    public async Task OnFarming_WhenStarted_LogsTheGamesWithoutPostingToDiscord()
    {
        ICardFarmSession session = NewWorker(Account(), Webhook);
        Task<string?> posted = WebhookPostAsync();

        session.OnFarming([730, 570], started: true);
        session.OnFarmingDone(wasFarming: true);

        // The first post is the end of the run: the start is no longer sent.
        string? body = await posted;
        Assert.Contains("Card farming done", body, StringComparison.Ordinal);
        Assert.Contains("Card farming 2 game(s), 0 drop(s) left", Events());
    }

    [Fact]
    public async Task OnFarmingDone_AfterARun_PostsTheEndAndLogsIt()
    {
        ICardFarmSession session = NewWorker(Account(), Webhook);
        Task<string?> posted = WebhookPostAsync();

        session.OnFarmingDone(wasFarming: true);

        string? body = await posted;
        Assert.Contains("Card farming done", body, StringComparison.Ordinal);
        Assert.Equal(["No card drops remaining — card farming done"], Events());
    }

    [Fact]
    public void OnFarmingDone_WithNothingAnnounced_GivesTheConfiguredGamesBack()
    {
        ICardFarmSession session = NewWorker(Account());
        session.SwapAnnouncedApps([]);

        session.OnFarmingDone(wasFarming: false);

        Assert.Equal([440u], _announcer.SetAppsCalls[^1]);
    }

    [Theory]
    [InlineData(true, "Idle", true, true)]
    [InlineData(false, null, false, false)]
    public void FarmSession_ReportsTheToggleAndTheTitleButCannotReadBadgesLoggedOff(
        bool farmCards, string? title, bool keepFarming, bool hasTitle)
    {
        ICardFarmSession session = NewWorker(Account() with { FarmCards = farmCards, CustomGameTitle = title });

        Assert.Equal((keepFarming, hasTitle, false), (session.KeepFarming, session.HasCustomTitle, session.CanReadBadges));
    }

    [Fact]
    public void NewWorker_IsStoppedWithNothingReadYet()
    {
        SteamPresenceWorker worker = NewWorker(Account());

        Assert.Equal(
            (WorkerStatus.Stopped, (string?)null, (IReadOnlyList<CardDropGame>?)null, new AccountHealth()),
            (worker.Status, worker.LastError, worker.CardDrops, worker.Health));
        Assert.Empty(worker.Achievements);
    }

    private sealed class FakeAnnouncer : IGamePresenceAnnouncer
    {
        public IReadOnlyList<uint> AppIds { get; set; } = [];

        public List<IReadOnlyList<uint>> SetAppsCalls { get; } = [];

        public string? CustomTitle { get; private set; }

        public void SetApps(IReadOnlyList<uint> appIds) => SetAppsCalls.Add(appIds.ToList());

        public void SetRichPresence(IReadOnlyDictionary<string, string>? richPresence)
        {
        }

        public void SetCustomTitle(string? customTitle) => CustomTitle = customTitle;

        public OnlineStatus OnlineStatus { get; private set; }

        public void SetOnlineStatus(OnlineStatus status) => OnlineStatus = status;

        public void Announce(SteamClient client, SteamFriends friends) =>
            throw new InvalidOperationException("a logged-off worker must not announce");

        public void ClearPresence(SteamClient client, SteamFriends friends) =>
            throw new InvalidOperationException("a logged-off worker must not clear the presence");
    }

    private sealed class NoTokenStore : ITokenStore
    {
        public string? Load() => null;

        public bool Save(string token) => true;

        public void Delete()
        {
        }
    }
}
