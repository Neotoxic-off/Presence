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
    public async Task StartAll_StartsTheStoppedAccountWithAGameAndNamesIt()
    {
        AddAccount();
        AddAccount("bob", appId: 0);
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session, idleWorkers: true);

        IReadOnlyList<string> starting = manager.StartAll(CancellationToken.None);

        Assert.Equal((Alice, Alice), (string.Join(",", starting), string.Join(",", manager.RunningUsernames)));
    }

    [Fact]
    public async Task StopAllWorkersAsync_StopsEveryRunningAccount()
    {
        AddAccount();
        AddAccount("bob");
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session, idleWorkers: true);
        manager.Start(Alice);
        manager.Start("bob");

        await manager.StopAllWorkersAsync();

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
        Assert.Equal(["Stopped — auto-start off", "Stopped"], embeds.Skip(1).Select(embed => embed.Fields?[0].Value));
        Assert.All(embeds.Skip(1), embed => Assert.Equal(string.Empty, embed.Title));
    }

    [Fact]
    public void ComposeRoster_AccountEmbed_LinksTheGameAndShowsTheEmulatedTime()
    {
        WriteStats();
        AddAccount();
        using PresenceManager manager = NewManager();

        DiscordNotifier.Embed embed = manager.ComposeRoster()[1];

        Assert.Equal("**1.5 h** on [Team Fortress 2](https://store.steampowered.com/app/440)", embed.Description);
        Assert.Equal([("Status", "Stopped — auto-start off"), ("Profile", "Human")], embed.Fields);
        Assert.Equal(DiscordNotifier.Gray, embed.Color);
        Assert.Equal((Alice, (string?)null, SteamAvatars.UrlFor(null)), (embed.AuthorName, embed.AuthorUrl, embed.AuthorAvatarUrl));
        Assert.Null(embed.ThumbnailUrl);
    }

    [Theory]
    [InlineData(570u, null, "[App 570](https://store.steampowered.com/app/570)")]
    [InlineData(570u, "Dota", "[Dota](https://store.steampowered.com/app/570)")]
    public void ComposeRoster_GameWithoutAResolvedName_FallsBackToTheAccountNameThenTheAppId(
        uint appId, string? gameName, string expected)
    {
        AddAccount(appId: appId, gameName: gameName);
        using PresenceManager manager = NewManager();

        Assert.Equal($"**0 min** on {expected}", manager.ComposeRoster()[1].Description);
    }

    [Fact]
    public void ComposeRoster_GameNameHoldingALink_LinksOnlyTheStorePageOnTelegram()
    {
        AddAccount(appId: 570, gameName: "x](https://e.vil");
        using PresenceManager manager = NewManager();

        string html = MessageText.Html(manager.ComposeRoster()[1].Description);

        Assert.Equal("""<b>0 min</b> on <a href="https://store.steampowered.com/app/570">x](https://e.vil</a>""", html);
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

        Assert.Equal(("Emulated", $"**{expected}**"), embeds[0].Fields?[2]);
        Assert.Equal($"**{expected}** on [Team Fortress 2](https://store.steampowered.com/app/440)", embeds[1].Description);
    }

    [Fact]
    public void ComposeDailyRecap_StoppedAccount_ShowsStatusWalletAndHealth()
    {
        AddAccount();
        using PresenceManager manager = NewManager();

        IReadOnlyList<DiscordNotifier.Embed> embeds = manager.ComposeDailyRecap();

        Assert.Equal(
            ("Daily recap · Monday 30 November", "**1** account needs attention.", DiscordNotifier.Pink),
            (embeds[0].Title, embeds[0].Description, embeds[0].Color));
        Assert.Equal([("Accounts", "**1**"), ("In game", "**0**"), ("Emulated", "**0 min**")], embeds[0].Fields);
        Assert.Equal([("Status", "Stopped"), ("Wallet", "—"), ("Health", "Login missing")], embeds[1].Fields);
        Assert.Equal((string.Empty, DiscordNotifier.Orange, Alice), (embeds[1].Title, embeds[1].Color, embeds[1].AuthorName));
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
    public async Task RunDailyRecapLoopAsync_KeepsOnlyTheSummaryInTheFeed()
    {
        AddAccount();
        AddAccount("bob");
        using CancellationTokenSource run = new();
        ImmediateClock clock = new(run, fires: 1);
        using PresenceManager manager = new(
            _options, _accounts, _cipher, new StubHttp(), clock, TestNotifier.Silent(_directory), Logger.None);

        await manager.RunDailyRecapLoopAsync(run.Token);

        Assert.StartsWith("Daily recap · ", Assert.Single(FeedTitles()), StringComparison.Ordinal);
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

    private static readonly ClaimLogonFailure Refused = new("Steam refused the logon: AccessDenied", TokenRejected: false);

    private static Func<Task<FreeLicenseResult>> MustNotClaim =>
        () => throw new InvalidOperationException("must not claim");

    private PresenceManager NewManager(FakeClaimSession session, TimeProvider? clock = null, bool idleWorkers = false) =>
        new(_options, _accounts, _cipher, new StubHttp(), clock ?? _clock, TestNotifier.Silent(_directory), Logger.None)
        {
            ClaimSessionFactory = _ =>
            {
                session.Opened++;
                return session;
            },
            // A started worker that never connects: no test opens a Steam CM session.
            RunWorker = idleWorkers
                ? (_, token) => Task.Delay(Timeout.Infinite, token)
                : (worker, token) => worker.RunAsync(token),
        };

    private void AddLinkedAccount()
    {
        AddAccount();
        SaveToken(Jwt(ManualClock.Start.AddDays(30)));
    }

    private static FakeClaimSession LoggedOn() => new(Task.FromResult<ClaimLogonFailure?>(null));

    [Fact]
    public async Task WithClaimSessionAsync_StoppedAccount_ClaimsInAClaimOnlySessionThenClosesIt()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session);
        (bool Running, bool Claiming, WorkerStatus Status) during = default;

        FreeLicenseResult result = await manager.WithClaimSessionAsync(
            Alice,
            async () =>
            {
                during = (manager.IsRunning(Alice), manager.IsClaiming(Alice), manager.GetStatus(Alice).Status);
                return await manager.RequestFreeLicensesAsync(Alice, [440]);
            },
            CancellationToken.None);

        Assert.Equal((true, "claimed in the claim-only session"), (result.Ok, result.Message));
        Assert.Equal((false, true, WorkerStatus.Stopped), during);
        Assert.Equal((1, true, false), (session.Opened, session.Disposed, manager.IsClaiming(Alice)));
        Assert.False((await manager.RequestFreeLicensesAsync(Alice, [440])).Ok);
    }

    [Fact]
    public async Task WithClaimSessionAsync_RunningAccount_ClaimsOnItsWorkerWithoutASession()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session, idleWorkers: true);
        manager.Start(Alice);

        FreeLicenseResult result = await manager.WithClaimSessionAsync(
            Alice, () => manager.RequestFreeLicensesAsync(Alice, [440]), CancellationToken.None);
        await manager.StopAllAsync();

        Assert.Equal((false, "Account is not logged on"), (result.Ok, result.Message));
        Assert.Equal(0, session.Opened);
    }

    [Theory]
    [InlineData(true, null, "No refresh token — re-link the account with a QR code")]
    [InlineData(true, -1, "Refresh token expired — re-link the account with a QR code")]
    [InlineData(false, null, "Unknown account 'alice'")]
    public async Task WithClaimSessionAsync_StoppedAccountThatCannotLogOn_SaysWhyWithoutOpeningASession(
        bool known, int? tokenDaysLeft, string reason)
    {
        if (known)
        {
            AddAccount();
        }

        if (tokenDaysLeft is { } days)
        {
            SaveToken(Jwt(ManualClock.Start.AddDays(days)));
        }

        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session);

        FreeLicenseResult result = await manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None);

        Assert.Equal((false, reason), (result.Ok, result.Message));
        Assert.Equal(0, session.Opened);
    }

    [Fact]
    public async Task WithClaimSessionAsync_SessionThatCannotLogOn_ReturnsItsReasonAndCloses()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = new(Task.FromResult<ClaimLogonFailure?>(Refused));
        using PresenceManager manager = NewManager(session);

        FreeLicenseResult result = await manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None);

        Assert.Equal((false, "Steam refused the logon: AccessDenied"), (result.Ok, result.Message));
        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task WithClaimSessionAsync_TokenSteamRejected_IsNotTriedAgainUntilTheAccountIsRelinked()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = new(Task.FromResult<ClaimLogonFailure?>(
            new ClaimLogonFailure("Steam refused the stored token (AccessDenied) — re-link the account with a QR code", TokenRejected: true)));
        using PresenceManager manager = NewManager(session);

        await manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None);
        FreeLicenseResult again = await manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None);
        int openedBeforeRelink = session.Opened;
        SaveToken(Jwt(ManualClock.Start.AddDays(60)));
        File.SetLastWriteTimeUtc(TokenPath(), DateTime.UtcNow.AddMinutes(1));
        await manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None);

        Assert.Equal("Steam refused the stored token (AccessDenied) — re-link the account with a QR code", again.Message);
        Assert.Equal((1, 2), (openedBeforeRelink, session.Opened));
    }

    [Fact]
    public async Task WithClaimSessionAsync_SessionThatNeverLogsOn_TimesOutAndCloses()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = new(new TaskCompletionSource<ClaimLogonFailure?>().Task);
        InstantClock clock = new();
        using PresenceManager manager = NewManager(session, clock);

        FreeLicenseResult result = await manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None);

        Assert.Equal((false, "Steam did not log the account on within 30 s"), (result.Ok, result.Message));
        Assert.Contains(PresenceManager.ClaimLogonTimeout, clock.Waits);
        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task WithClaimSessionAsync_CancelledWhileLoggingOn_ThrowsAndCloses()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = new(new TaskCompletionSource<ClaimLogonFailure?>().Task);
        using PresenceManager manager = NewManager(session);
        using CancellationTokenSource cancel = new();

        Task<FreeLicenseResult> claim = manager.WithClaimSessionAsync(Alice, MustNotClaim, cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => claim);
        Assert.Equal((true, false), (session.Disposed, manager.IsClaiming(Alice)));
    }

    [Fact]
    public async Task WithClaimSessionAsync_ClaimThatThrows_ClosesTheSessionAndFreesTheAccount()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None));

        Assert.Equal((true, false), (session.Disposed, manager.IsClaiming(Alice)));
    }

    [Fact]
    public async Task WithClaimSessionAsync_SecondClaimWhileOneIsOpen_IsRefused()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session);
        TaskCompletionSource<FreeLicenseResult> release = new();

        Task<FreeLicenseResult> first = manager.WithClaimSessionAsync(Alice, () => release.Task, CancellationToken.None);
        FreeLicenseResult second = await manager.WithClaimSessionAsync(Alice, MustNotClaim, CancellationToken.None);
        release.SetResult(new FreeLicenseResult(true, [], "first"));

        Assert.Equal((false, "A claim is already running on this account"), (second.Ok, second.Message));
        Assert.Equal("first", (await first).Message);
        Assert.Equal(1, session.Opened);
    }

    [Fact]
    public async Task StartAndDelete_DuringAClaimSession_AreRefusedAndKeepTheAccount()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session);
        TaskCompletionSource<FreeLicenseResult> release = new();
        Task<FreeLicenseResult> claim = manager.WithClaimSessionAsync(Alice, () => release.Task, CancellationToken.None);

        bool started = manager.Start(Alice);
        bool deleted = await manager.DeleteAsync(Alice);
        release.SetResult(new FreeLicenseResult(true, [], "done"));
        await claim;

        Assert.Equal((false, false, false), (started, deleted, manager.IsRunning(Alice)));
        Assert.True(File.Exists(TokenPath()));
    }

    [Fact]
    public async Task StopAllAsync_LogsOffAnOpenClaimSession()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = LoggedOn();
        using PresenceManager manager = NewManager(session);
        TaskCompletionSource<FreeLicenseResult> release = new();
        Task<FreeLicenseResult> claim = manager.WithClaimSessionAsync(Alice, () => release.Task, CancellationToken.None);

        await manager.StopAllAsync();
        bool loggedOffBeforeTheClaimEnded = session.Disposed;
        release.SetResult(new FreeLicenseResult(false, [], "Account is not logged on"));
        await claim;

        Assert.True(loggedOffBeforeTheClaimEnded);
    }

    [Fact]
    public async Task KnownOwnedAmong_AfterAClaimSession_AnswersFromTheLastReadLibraryPlusTheGrants()
    {
        AddLinkedAccount();
        await using FakeClaimSession session = LoggedOn();
        session.Owns = [440];
        using PresenceManager manager = NewManager(session);

        await manager.WithClaimSessionAsync(
            Alice,
            async () =>
            {
                await manager.OwnedAppsAsync([440, 570, 730], null);
                return new FreeLicenseResult(true, [570u], "added");
            },
            CancellationToken.None);
        IReadOnlyDictionary<string, IReadOnlyList<uint>> listed = await manager.OwnedAppsAsync([440, 570, 730], null);

        Assert.Equal([440u, 570u], manager.KnownOwnedAmong(Alice, [440, 570, 730]));
        Assert.Equal([440u, 570u], listed[Alice]);
        Assert.Null(manager.KnownOwnedAmong(Alice, [440, 999]));
        Assert.Null(manager.KnownOwnedAmong("bob", [440]));
    }

    [Fact]
    public async Task ClaimOnlySession_DisposedTwice_LogsOffOnce()
    {
        AddLinkedAccount();
        using PresenceManager manager = NewManager();
        IClaimOnlySession session = manager.ClaimSessionFactory(new AccountRecord { Username = Alice, AppId = 440 });

        await session.DisposeAsync();
        Exception? second = await Record.ExceptionAsync(async () => await session.DisposeAsync());

        Assert.Null(second);
    }

    private sealed class FakeClaimSession(Task<ClaimLogonFailure?> open) : IClaimOnlySession
    {
        public int Opened { get; set; }

        public bool Disposed { get; private set; }

        public IReadOnlyList<uint> Owns { get; set; } = [];

        public Task<ClaimLogonFailure?> OpenAsync() => open;

        public Task<FreeLicenseResult> RequestFreeLicensesAsync(
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages = null) =>
            Task.FromResult(new FreeLicenseResult(true, appIds, "claimed in the claim-only session"));

        public Task<IReadOnlyList<uint>?> OwnedAmongAsync(
            IReadOnlyList<uint> appIds,
            IReadOnlyDictionary<uint, uint>? freePackages) =>
            Task.FromResult<IReadOnlyList<uint>?>([.. appIds.Where(Owns.Contains)]);

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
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
