using Presence.Steam;
using Serilog.Core;
using SteamKit2;
using Xunit;
using static Presence.Tests.StoreItems;

namespace Presence.Tests;

/// <summary>
/// Free promotions caught from PICS package changes. The KeyValues follow the
/// shape of public PICS package dumps (SteamDB); they are not a live capture.
/// </summary>
public sealed class PicsPromoWatcherTests : IDisposable
{
    private const string Promo = """
        "500"
        {
            "packageid"     "500"
            "billingtype"   "12"
            "licensetype"   "1"
            "status"        "0"
            "extended"
            {
                "starttime"     "1765555200"
                "expirytime"    "1766160000"
            }
            "appids"
            {
                "0"     "50"
            }
        }
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-pics-").FullName;
    private readonly InstantClock _clock = new();
    private readonly StubHttp _http = new(_ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    private readonly FakeStoreSession _store = new();
    private readonly FreeGamesWatcher _feed;

    public PicsPromoWatcherTests()
    {
        _feed = new FreeGamesWatcher(_http, Path.Combine(_directory, "free.json"), TestNotifier.Silent(_directory), _clock, Logger.None)
        {
            StoreSource = () => _store,
        };
        _store.Packages = new Dictionary<uint, KeyValue> { [500] = Vdf(Promo) };
        _store.Items = [Game(50, "Fifty", discount: 100)];
    }

    private string StatePath => Path.Combine(_directory, "pics.txt");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<string, uint[]?> Packages => new()
    {
        { Promo, [50] },
        { Promo.Replace("\"12\"", "\"0\"", StringComparison.Ordinal), [50] },
        { Promo.Replace("\"12\"", "\"1\"", StringComparison.Ordinal), null },
        { Promo.Replace("\"billingtype\"   \"12\"", string.Empty, StringComparison.Ordinal), null },
        { Promo.Replace("\"status\"        \"0\"", "\"status\" \"2\"", StringComparison.Ordinal), null },
        { Promo.Replace("\"starttime\"", "\"freeweekend\" \"1\" \"starttime\"", StringComparison.Ordinal), null },
        { Promo.Replace("\"0\"     \"50\"", string.Empty, StringComparison.Ordinal), null },
    };

    [Theory]
    [MemberData(nameof(Packages))]
    public void Hint_ReadsFreeOnDemandOrNoCostAvailablePackagesWithApps(string vdf, uint[]? appIds) =>
        Assert.Equal(appIds, PicsFreePackages.Hint(500, Vdf(vdf))?.AppIds);

    [Fact]
    public async Task PollAsync_FirstPoll_OnlyRemembersTheChangeNumber()
    {
        _store.Changes.Add(new PicsChanges(1000, true, []));

        Assert.Empty(await Watcher().PollAsync(CancellationToken.None));
        Assert.Equal(1000u, Watcher().ChangeNumber);
        Assert.Empty(_store.PackageCalls);
    }

    [Fact]
    public async Task PollAsync_AChangedFreePackageTheStoreConfirms_JoinsTheFreeGamesList()
    {
        PicsPromoWatcher watcher = Started(990);
        _store.Changes.Add(new PicsChanges(1000, false, [500, 501]));

        IReadOnlyList<FreeGame> found = await watcher.PollAsync(CancellationToken.None);

        Assert.Equal([new FreeGame(50, "Fifty", false, ManualClock.Start.ToString("O"), 500)], found);
        Assert.Equal(found, _feed.Current);
        Assert.Equal([990u], _store.ChangesAsked);
        Assert.Equal(1000u, Watcher().ChangeNumber);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PollAsync_AHintTheStoreListsAsFreeToPlayOrPaid_IsDropped(bool paid)
    {
        _store.Items = [paid ? Game(50, "Fifty", discount: 50) : Game(50, "Fifty", isFree: true)];
        PicsPromoWatcher watcher = Started(990);
        _store.Changes.Add(new PicsChanges(1000, false, [500]));

        Assert.Empty(await watcher.PollAsync(CancellationToken.None));
        Assert.Empty(_feed.Current);
    }

    [Fact]
    public async Task PollAsync_AGameAlreadyListed_IsNotAddedTwice()
    {
        await _feed.AddFoundAsync([new FreeGame(50, "Fifty", false, "earlier", 500)], CancellationToken.None);
        PicsPromoWatcher watcher = Started(990);
        _store.Changes.Add(new PicsChanges(1000, false, [500]));

        await watcher.PollAsync(CancellationToken.None);

        Assert.Equal("earlier", Assert.Single(_feed.Current).FirstSeen);
    }

    [Fact]
    public async Task PollAsync_ReadsAtMostAHundredPackagesInBatchesOfFifty()
    {
        PicsPromoWatcher watcher = Started(990);
        _store.Changes.Add(new PicsChanges(1000, false, [.. Enumerable.Range(1, 130).Select(id => (uint)id)]));

        await watcher.PollAsync(CancellationToken.None);

        Assert.Equal([50, 50], _store.PackageCalls.Select(call => call.Length));
    }

    [Fact]
    public async Task PollAsync_WithNoAccountLoggedOn_AsksNothing()
    {
        _feed.StoreSource = () => null;

        Assert.Empty(await Started(990).PollAsync(CancellationToken.None));
        Assert.Empty(_store.ChangesAsked);
    }

    [Fact]
    public async Task PollAsync_WhenSteamIsSilent_KeepsTheChangeNumber()
    {
        PicsPromoWatcher watcher = Started(990);

        await watcher.PollAsync(CancellationToken.None);

        Assert.Equal(990u, watcher.ChangeNumber);
    }

    [Fact]
    public async Task PollAsync_AGapTooOldForADiff_StartsFromTheNewChangeNumberWithoutReadingPackages()
    {
        PicsPromoWatcher watcher = Started(990);
        _store.Changes.Add(new PicsChanges(1000, true, [500]));

        Assert.Empty(await watcher.PollAsync(CancellationToken.None));
        Assert.Equal(1000u, Watcher().ChangeNumber);
        Assert.Empty(_store.PackageCalls);
    }

    [Fact]
    public async Task PollAsync_WhenPackageInfoIsSilent_KeepsTheChangeNumberToReadTheChangesAgain()
    {
        PicsPromoWatcher watcher = Started(990);
        _store.Packages = null;
        _store.Changes.Add(new PicsChanges(1000, false, [500]));

        await watcher.PollAsync(CancellationToken.None);

        Assert.Equal(990u, watcher.ChangeNumber);
        Assert.Equal(990u, Watcher().ChangeNumber);
    }

    [Fact]
    public async Task RunAsync_PollsEverySixtySeconds()
    {
        PicsPromoWatcher watcher = Started(990);
        using CancellationTokenSource stop = new();
        _clock.StopAt(PicsPromoWatcher.Interval, occurrence: 3, stop);

        await watcher.RunAsync(stop.Token);

        Assert.Equal([990u, 990u], _store.ChangesAsked);
    }

    /// <summary>A watcher whose last change number on disk is <paramref name="changeNumber"/>.</summary>
    private PicsPromoWatcher Started(uint changeNumber)
    {
        File.WriteAllText(StatePath, changeNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Watcher();
    }

    private PicsPromoWatcher Watcher() => new(_feed, StatePath, _clock, Logger.None);

    private static KeyValue Vdf(string text) =>
        KeyValue.LoadFromString(text) ?? throw new InvalidOperationException("bad VDF fixture");
}
