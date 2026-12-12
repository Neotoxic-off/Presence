using System.Globalization;
using System.Text;
using System.Text.Json;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Everything the manager answers without a live Steam session: snapshots
/// built from the stats and token files, recaps, and the not-running paths.
/// No test starts a worker: that would open a real Steam CM connection.
/// </summary>
public sealed class PresenceManagerTests : IDisposable
{
    private const string Alice = "alice";

    private static readonly string Today = ManualClock.Start.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static readonly string Yesterday = ManualClock.Start.UtcDateTime.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-manager-").FullName;
    private readonly SecretCipher _cipher = new("test-key", Logger.None);
    private readonly ManualClock _clock = new();
    private readonly JsonFileAccountRepository _accounts;
    private readonly PresenceOptions _options;

    public PresenceManagerTests()
    {
        _options = new PresenceOptions
        {
            TokenDirectory = Path.Combine(_directory, "tokens"),
            ImagesDirectory = Path.Combine(_directory, "images"),
            AccountsPath = Path.Combine(_directory, "accounts.json"),
            StatsPath = Path.Combine(_directory, "stats.json"),
            CatalogPath = Path.Combine(_directory, "catalog.json"),
            FreeGamesPath = Path.Combine(_directory, "free-games.json"),
            OtherStoresFreeGamesPath = Path.Combine(_directory, "free-games-other.json"),
        };
        _accounts = new JsonFileAccountRepository(_options.AccountsPath, Logger.None);

        // Known names (empty = known to have none), so no lookup leaves for the store.
        File.WriteAllText(
            Path.Combine(_directory, "gamenames.json"),
            """{"440":"Team Fortress 2","570":""}""");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private PresenceManager NewManager() =>
        new(_options, _accounts, _cipher, new StubHttp(), _clock, TestNotifier.Silent(_directory), Logger.None);

    private void AddAccount(string username = Alice, uint appId = 440, string? gameName = null, bool autoStart = false) =>
        _accounts.Upsert(new AccountRecord
        {
            Username = username,
            AppId = appId,
            GameName = gameName,
            AutoStart = autoStart,
            Profile = BehaviorProfile.Human,
        });

    private void WriteStats(long yesterdaySeconds = 1800)
    {
        var stats = new
        {
            Playtime = new Dictionary<string, Dictionary<string, Dictionary<string, long>>>
            {
                [Alice] = new()
                {
                    ["440"] = new() { [Today] = 3600, [Yesterday] = yesterdaySeconds },
                    ["570"] = new() { [Today] = 7200 },
                },
            },
            Counters = new Dictionary<string, Dictionary<string, long>>
            {
                [Alice] = new() { ["connects"] = 3, ["auths"] = 2, ["disconnects"] = 1, ["sessionConflicts"] = 4 },
            },
        };
        File.WriteAllText(_options.StatsPath, JsonSerializer.Serialize(stats));
    }

    private string TokenPath(string username = Alice) => Path.Combine(_options.TokenDirectory, $"{username}.token");

    private void SaveToken(string token) => new FileTokenStore(TokenPath(), _cipher, Logger.None).Save(token);

    private static string Jwt(DateTimeOffset expiresAt)
    {
        static string Encode(string json) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        return $"{Encode("""{"alg":"none"}""")}.{Encode($$"""{"exp":{{expiresAt.ToUnixTimeSeconds()}}}""")}.sig";
    }

    private AccountSnapshot Snapshot(string? gameName = null)
    {
        using PresenceManager manager = NewManager();
        return manager.GetSnapshot(new AccountRecord { Username = Alice, AppId = 440, GameName = gameName });
    }

    [Fact]
    public void GetSnapshot_StoppedAccount_ReportsStoppedWithNothingLive()
    {
        AccountSnapshot snapshot = Snapshot();

        Assert.Equal(
            (WorkerStatus.Stopped, (string?)null, (string?)null, false, (long?)null),
            (snapshot.Status, snapshot.LastError, snapshot.PersonaName, snapshot.ManuallyPaused, snapshot.SteamPlaytimeMinutes));
        Assert.Null(snapshot.Achievements);
        Assert.Null(snapshot.Health);
        Assert.Null(snapshot.CardDrops);
    }

    [Fact]
    public void GetSnapshot_WithStats_SumsTheAccountAppAndListsGamesMostPlayedFirst()
    {
        WriteStats();

        AccountSnapshot snapshot = Snapshot();

        Assert.Equal(90, snapshot.EmulatedMinutes);
        Assert.Equal("Team Fortress 2", snapshot.ResolvedGameName);
        Assert.Equal(
            [new GamePlaytime(570, 120, null), new GamePlaytime(440, 90, "Team Fortress 2")],
            snapshot.EmulatedByGame);
    }

    [Fact]
    public void GetSnapshot_AccountWithItsOwnGameName_NamesItsAppWithIt()
    {
        WriteStats();

        AccountSnapshot snapshot = Snapshot("My TF2");

        Assert.Equal("My TF2", snapshot.EmulatedByGame.Single(game => game.AppId == 440).Name);
    }

    [Fact]
    public void GetSnapshot_Daily_HasFourteenDaysEndingTodayInMinutes()
    {
        WriteStats();

        IReadOnlyList<DailyPlaytime> daily = Snapshot().Daily;

        Assert.Equal(14, daily.Count);
        Assert.Equal(new DailyPlaytime(Today, 180), daily[13]);
        Assert.Equal(new DailyPlaytime(Yesterday, 30), daily[12]);
    }

    [Fact]
    public void GetSnapshot_Counters_ComeFromTheStatsFile()
    {
        WriteStats();

        Assert.Equal(new ConnectionCounters(3, 2, 1, 4), Snapshot().Counters);
    }

    [Fact]
    public void GetSnapshot_NoStats_IsAllZero()
    {
        AccountSnapshot snapshot = Snapshot();

        Assert.Equal(0, snapshot.EmulatedMinutes);
        Assert.Empty(snapshot.EmulatedByGame);
        Assert.Equal(new ConnectionCounters(0, 0, 0, 0), snapshot.Counters);
    }

    [Fact]
    public void GetSnapshot_NoTokenFile_ReportsTheTokenMissing()
    {
        Assert.Equal(new TokenHealth(TokenHealth.Missing, null), Snapshot().Token);
    }

    [Theory]
    [InlineData(-1, TokenHealth.Expired)]
    [InlineData(0, TokenHealth.Expired)]
    [InlineData(1, TokenHealth.Expiring)]
    [InlineData(7 * 24 * 3600, TokenHealth.Expiring)]
    [InlineData(7 * 24 * 3600 + 1, TokenHealth.Ok)]
    public void GetSnapshot_TokenExpiry_IsExpiredExpiringWithinSevenDaysOrOk(int secondsLeft, string expected)
    {
        DateTimeOffset expiry = ManualClock.Start.AddSeconds(secondsLeft);
        SaveToken(Jwt(expiry));

        Assert.Equal(new TokenHealth(expected, expiry.ToUnixTimeSeconds()), Snapshot().Token);
    }

    [Fact]
    public void GetSnapshot_TokenWithoutReadableExpiry_CountsAsUsable()
    {
        SaveToken("opaque-refresh-token");

        Assert.Equal(new TokenHealth(TokenHealth.Ok, null), Snapshot().Token);
    }

    [Fact]
    public void GetSnapshot_TokenFileRewritten_IsReadAgain()
    {
        using PresenceManager manager = NewManager();
        AccountRecord account = new() { Username = Alice, AppId = 440 };
        SaveToken(Jwt(ManualClock.Start.AddDays(-1)));
        manager.GetSnapshot(account);
        SaveToken(Jwt(ManualClock.Start.AddDays(30)));
        File.SetLastWriteTimeUtc(TokenPath(), DateTime.UtcNow.AddMinutes(1));

        Assert.Equal(TokenHealth.Ok, manager.GetSnapshot(account).Token.State);
    }

    [Fact]
    public void GetSnapshot_TokenFileUnchanged_ReusesTheParsedExpiry()
    {
        using PresenceManager manager = NewManager();
        AccountRecord account = new() { Username = Alice, AppId = 440 };
        SaveToken(Jwt(ManualClock.Start.AddDays(-1)));
        DateTime writtenAt = File.GetLastWriteTimeUtc(TokenPath());
        manager.GetSnapshot(account);
        SaveToken(Jwt(ManualClock.Start.AddDays(30)));
        File.SetLastWriteTimeUtc(TokenPath(), writtenAt);

        Assert.Equal(TokenHealth.Expired, manager.GetSnapshot(account).Token.State);
    }

    [Fact]
    public void GetSnapshot_TokenDeletedAfterARead_ReportsMissing()
    {
        using PresenceManager manager = NewManager();
        AccountRecord account = new() { Username = Alice, AppId = 440 };
        SaveToken(Jwt(ManualClock.Start.AddDays(30)));
        manager.GetSnapshot(account);
        File.Delete(TokenPath());

        Assert.Equal(TokenHealth.Missing, manager.GetSnapshot(account).Token.State);
    }

    [Fact]
    public async Task NotRunningAccount_AnswersEveryLiveQueryAsStopped()
    {
        AddAccount();
        using PresenceManager manager = NewManager();

        Assert.False(manager.IsRunning(Alice));
        Assert.Empty(manager.RunningUsernames);
        Assert.Equal((WorkerStatus.Stopped, (string?)null), manager.GetStatus(Alice));
        Assert.Null(manager.GetAvatarHash(Alice));
        Assert.Null(manager.GetSteamId64(Alice));
        Assert.Empty(manager.GetAchievements(Alice));
        Assert.False(manager.SetManualPause(Alice, true));
        Assert.False(await manager.ApplyUpdateAsync(new AccountRecord { Username = Alice, AppId = 730 }));
        Assert.False(await manager.StopAsync(Alice));
    }

    [Fact]
    public async Task RequestFreeLicensesAsync_NotRunning_AsksToStartTheAccountFirst()
    {
        using PresenceManager manager = NewManager();

        FreeLicenseResult result = await manager.RequestFreeLicensesAsync(Alice, [440]);

        Assert.Equal((false, "Account is not running — start it first"), (result.Ok, result.Message));
        Assert.Empty(result.Granted);
    }

    [Fact]
    public async Task OwnedAppsAsync_WithNoRunningAccount_IsEmpty()
    {
        using PresenceManager manager = NewManager();

        IReadOnlyDictionary<string, IReadOnlyList<uint>> owned = await manager.OwnedAppsAsync([440], null);

        Assert.Empty(owned);
    }

    [Theory]
    [InlineData("nobody", 440)]
    [InlineData(Alice, 0)]
    public void Start_UnknownAccountOrNoGamePicked_StartsNothing(string username, uint appId)
    {
        AddAccount(appId: appId);
        using PresenceManager manager = NewManager();

        Assert.False(manager.Start(username));
        Assert.False(manager.IsRunning(username));
    }

    [Fact]
    public async Task StartAllAutoStartAsync_AutoStartAccountWithoutAGame_IsSkipped()
    {
        AddAccount(appId: 0, autoStart: true);
        using PresenceManager manager = NewManager();

        await manager.StartAllAutoStartAsync(CancellationToken.None);

        Assert.Empty(manager.RunningUsernames);
    }

    [Fact]
    public async Task DeleteAsync_RemovesTheTokenAndTheStats()
    {
        WriteStats();
        SaveToken("opaque-refresh-token");
        using PresenceManager manager = NewManager();

        await manager.DeleteAsync(Alice);
        manager.FlushStats();

        Assert.False(File.Exists(TokenPath()));
        Assert.DoesNotContain(Alice, await File.ReadAllTextAsync(_options.StatsPath), StringComparison.Ordinal);
        Assert.Equal(0, manager.GetSnapshot(new AccountRecord { Username = Alice, AppId = 440 }).EmulatedMinutes);
    }

    [Fact]
    public void GetRecentEvents_ReadsTheEventLogInTheDataFolder()
    {
        ActivityEvent stored = new("2026-12-01T00:00:00.0000000+00:00", Alice, "info", "Connected");
        File.WriteAllText(Path.Combine(_directory, "events.json"), JsonSerializer.Serialize(new[] { stored }));
        using PresenceManager manager = NewManager();

        Assert.Equal([stored], manager.GetRecentEvents(10));
    }

    [Fact]
    public void NotifyAppStopping_WithoutAWebhook_SendsNothing()
    {
        StubHttp http = new();
        using PresenceManager manager = new(
            _options, _accounts, _cipher, http, _clock, TestNotifier.Create(_directory, http, _clock), Logger.None);

        manager.NotifyAppStopping();

        Assert.Empty(http.Requests);
    }

    [Fact]
    public void ComposeRoster_StartsWithTheSummaryThenOneEmbedPerAccount()
    {
        AddAccount();
        AddAccount("bob", appId: 570, autoStart: true);
        using PresenceManager manager = NewManager();

        IReadOnlyList<DiscordNotifier.Embed> embeds = manager.ComposeRoster();

        Assert.Equal("Presence started", embeds[0].Title);
        Assert.Equal([("Accounts", "**2**"), ("Running", "**0**")], embeds[0].Fields);
        Assert.Equal(["Stopped — auto-start off", "Stopped"], embeds.Skip(1).Select(embed => embed.Title));
    }

    [Fact]
    public void ComposeRoster_AccountEmbed_LinksTheGameAndShowsTheEmulatedTime()
    {
        WriteStats();
        AddAccount();
        using PresenceManager manager = NewManager();

        DiscordNotifier.Embed embed = manager.ComposeRoster()[1];

        Assert.Equal(
            [
                ("Game", "[Team Fortress 2](https://store.steampowered.com/app/440)"),
                ("Emulated", "**1.5 h**"),
                ("Profile", "Human"),
            ],
            embed.Fields);
        Assert.Equal(DiscordNotifier.Gray, embed.Color);
        Assert.Equal((Alice, (string?)null), (embed.AuthorName, embed.AuthorUrl));
        Assert.Equal(SteamAvatars.UrlFor(null), embed.ThumbnailUrl);
    }

    [Theory]
    [InlineData(570u, null, "[App 570](https://store.steampowered.com/app/570)")]
    [InlineData(570u, "Dota", "[Dota](https://store.steampowered.com/app/570)")]
    public void ComposeRoster_GameWithoutAResolvedName_FallsBackToTheAccountNameThenTheAppId(
        uint appId, string? gameName, string expected)
    {
        AddAccount(appId: appId, gameName: gameName);
        using PresenceManager manager = NewManager();

        Assert.Equal(("Game", expected), manager.ComposeRoster()[1].Fields?[0]);
    }

    [Fact]
    public void ComposeDailyRecap_NoAccount_IsEmpty()
    {
        using PresenceManager manager = NewManager();

        Assert.Empty(manager.ComposeDailyRecap());
    }

    [Theory]
    [InlineData(0, "0 min")]
    [InlineData(3540, "59 min")]
    [InlineData(3600, "1 h")]
    [InlineData(5400, "1.5 h")]
    public void ComposeDailyRecap_Yesterday_IsInMinutesUnderAnHourElseHours(long seconds, string expected)
    {
        WriteStats(yesterdaySeconds: seconds);
        AddAccount();
        using PresenceManager manager = NewManager();

        IReadOnlyList<DiscordNotifier.Embed> embeds = manager.ComposeDailyRecap();

        Assert.Equal(("Yesterday", $"**{expected}**"), embeds[0].Fields?[1]);
        Assert.Equal(("Total yesterday", $"**{expected}**"), embeds[1].Fields?[1]);
    }

    [Fact]
    public void ComposeDailyRecap_StoppedAccount_ShowsStatusWalletAndHealth()
    {
        AddAccount();
        using PresenceManager manager = NewManager();

        IReadOnlyList<DiscordNotifier.Embed> embeds = manager.ComposeDailyRecap();

        Assert.Equal(
            [
                ("Game", "[Team Fortress 2](https://store.steampowered.com/app/440)"),
                ("Yesterday", "**0 min**"),
                ("Status", "Stopped"),
                ("Wallet", "—"),
                ("Health", "🔑 Token missing"),
            ],
            embeds[0].Fields);
        Assert.Equal(("📊 Daily recap — total", ("Accounts", "**1**")), (embeds[1].Title, embeds[1].Fields?[0]));
    }

    [Theory]
    [InlineData("2026-12-01T00:00:00Z", "2026-12-01T08:00:00Z")]
    [InlineData("2026-12-01T07:59:59Z", "2026-12-01T08:00:00Z")]
    [InlineData("2026-12-01T08:00:00Z", "2026-12-02T08:00:00Z")]
    [InlineData("2026-12-31T23:00:00Z", "2027-01-01T08:00:00Z")]
    public void NextDailyRecapUtc_IsTheNextEightOClockStrictlyAfterNow(string now, string expected)
    {
        DateTimeOffset next = PresenceManager.NextDailyRecapUtc(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture));

        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), next);
    }

    [Fact]
    public async Task StartAndAnnounceAsync_WaitsTwentySecondsBeforeTheRoster()
    {
        AddAccount();
        using CancellationTokenSource run = new();
        ImmediateClock clock = new(run, fires: 1);
        using PresenceManager manager = new(
            _options, _accounts, _cipher, new StubHttp(), clock, TestNotifier.Silent(_directory), Logger.None);

        await manager.StartAndAnnounceAsync(run.Token);

        Assert.Equal([TimeSpan.FromSeconds(20)], clock.DueTimes);
    }

    [Fact]
    public async Task StartAndAnnounceAsync_KeepsOnlyTheRosterSummaryInTheFeed()
    {
        AddAccount();
        AddAccount("bob");
        using CancellationTokenSource run = new();
        ImmediateClock clock = new(run, fires: 1);
        using PresenceManager manager = new(
            _options, _accounts, _cipher, new StubHttp(), clock, TestNotifier.Silent(_directory), Logger.None);

        await manager.StartAndAnnounceAsync(run.Token);

        Assert.Equal(["Presence started"], FeedTitles());
    }

    [Fact]
    public async Task RunDailyRecapLoopAsync_KeepsOnlyTheTotalInTheFeed()
    {
        AddAccount();
        AddAccount("bob");
        using CancellationTokenSource run = new();
        ImmediateClock clock = new(run, fires: 1);
        using PresenceManager manager = new(
            _options, _accounts, _cipher, new StubHttp(), clock, TestNotifier.Silent(_directory), Logger.None);

        await manager.RunDailyRecapLoopAsync(run.Token);

        Assert.Equal(["📊 Daily recap — total"], FeedTitles());
    }

    private List<string> FeedTitles() =>
        new NotificationFeed(Path.Combine(_directory, "notifications.json"), _clock, Logger.None)
            .Page().Items.Select(item => item.Title).ToList();

    [Fact]
    public async Task RunDailyRecapLoopAsync_WaitsUntilTheNextEightOClockEachTime()
    {
        AddAccount();
        using CancellationTokenSource run = new();
        ImmediateClock clock = new(run, fires: 1);
        using PresenceManager manager = new(
            _options, _accounts, _cipher, new StubHttp(), clock, TestNotifier.Silent(_directory), Logger.None);

        await manager.RunDailyRecapLoopAsync(run.Token);

        Assert.Equal([TimeSpan.FromHours(20), TimeSpan.FromHours(20)], clock.DueTimes);
    }

    /// <summary>
    /// Stands at <see cref="ManualClock.Start"/> and fires the first
    /// <paramref name="fires"/> timers at once; the next one cancels the run.
    /// </summary>
    private sealed class ImmediateClock(CancellationTokenSource run, int fires) : TimeProvider
    {
        public List<TimeSpan> DueTimes { get; } = [];

        public override DateTimeOffset GetUtcNow() => ManualClock.Start;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            DueTimes.Add(dueTime);
            Action next = DueTimes.Count <= fires ? () => callback(state) : run.Cancel;
            next();
            return new InertTimer();
        }
    }

    private sealed class InertTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
