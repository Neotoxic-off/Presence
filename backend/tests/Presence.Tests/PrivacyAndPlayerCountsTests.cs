using Presence.Steam.Progress;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

public sealed class PrivacyAndPlayerCountsTests
{
    private readonly ManualClock _clock = new();
    private readonly FakeProgressAccounts _accounts = new();
    private readonly FakeProgressAccount _alice = new();

    public PrivacyAndPlayerCountsTests() => _accounts.Live["alice"] = _alice;

    [Theory]
    [InlineData(1, "private")]
    [InlineData(2, "friendsOnly")]
    [InlineData(3, "public")]
    [InlineData(0, "unknown")]
    [InlineData(9, "unknown")]
    public void StateOf_MapsSteamsPrivacyStates(int state, string expected)
    {
        Assert.Equal(expected, PrivacyAudit.StateOf(state));
    }

    [Fact]
    public void Build_AllPublic_HasNoWarning()
    {
        PrivacyReport report = PrivacyAudit.Build(new CPrivacySettings
        {
            privacy_state = 3,
            privacy_state_inventory = 3,
            privacy_state_ownedgames = 3,
            privacy_state_friendslist = 2,
        });

        Assert.Equal(("public", "public", "public", "friendsOnly"), (report.Profile, report.Inventory, report.GameDetails, report.Friends));
        Assert.Empty(report.Warnings);
        Assert.Equal(PrivacyAudit.SettingsUrl, report.SettingsUrl);
    }

    [Theory]
    [InlineData(1, 3, "gameDetails", "Public hours", "Game details are not public, so other people cannot see the hours on this profile.")]
    [InlineData(2, 3, "gameDetails", "Public hours", "Game details are not public, so other people cannot see the hours on this profile.")]
    [InlineData(3, 1, "inventory", "Public inventory", "The inventory is not public, so other people cannot see it.")]
    public void Build_PrivateSetting_SaysWhatOthersCannotSee(int gameDetails, int inventory, string setting, string feature, string message)
    {
        PrivacyReport report = PrivacyAudit.Build(new CPrivacySettings
        {
            privacy_state_ownedgames = gameDetails,
            privacy_state_inventory = inventory,
        });

        Assert.Equal(new PrivacyWarning(setting, feature, message), Assert.Single(report.Warnings));
    }

    [Fact]
    public void Build_UnknownStates_DoNotWarn()
    {
        Assert.Empty(PrivacyAudit.Build(new CPrivacySettings()).Warnings);
    }

    [Fact]
    public async Task PlayerCounts_CachesForTenMinutes_SharedAcrossCalls()
    {
        _alice.Players[730] = 1_000;
        PlayerCounts counts = new(_accounts, _clock);

        await counts.GetAsync([730]);
        _alice.Players[730] = 2_000;
        IReadOnlyDictionary<uint, uint> cached = await counts.GetAsync([730, 730]);
        _clock.Now += PlayerCounts.CacheTtl;
        IReadOnlyDictionary<uint, uint> fresh = await counts.GetAsync([730]);

        Assert.Equal(1_000u, cached[730]);
        Assert.Equal(2_000u, fresh[730]);
        Assert.Equal([730u, 730u], _alice.PlayerReads);
    }

    [Fact]
    public async Task PlayerCounts_ReadsAtMostOneBatch_AndLeavesOutSilentGames()
    {
        foreach (uint appId in Enumerable.Range(1, 30).Select(id => (uint)id))
        {
            _alice.Players[appId] = appId;
        }

        _alice.Players.Remove(5);

        IReadOnlyDictionary<uint, uint> result = await new PlayerCounts(_accounts, _clock)
            .GetAsync(Enumerable.Range(1, 30).Select(id => (uint)id));

        Assert.Equal(PlayerCounts.MaxBatch, _alice.PlayerReads.Count);
        Assert.Equal(PlayerCounts.MaxBatch - 1, result.Count);
        Assert.False(result.ContainsKey(5));
    }

    [Fact]
    public async Task PlayerCounts_SilentGame_IsNotAskedAgainWithinTheTtl()
    {
        PlayerCounts counts = new(_accounts, _clock);

        await counts.GetAsync([730]);
        _clock.Now += PlayerCounts.CacheTtl - TimeSpan.FromSeconds(1);
        IReadOnlyDictionary<uint, uint> again = await counts.GetAsync([730]);

        Assert.Empty(again);
        Assert.Equal([730u], _alice.PlayerReads);
    }

    [Fact]
    public async Task PlayerCounts_NewRead_DropsExpiredEntries()
    {
        _alice.Players[730] = 1_000;
        _alice.Players[570] = 500;
        PlayerCounts counts = new(_accounts, _clock);

        await counts.GetAsync([730]);
        _clock.Now += PlayerCounts.CacheTtl;
        await counts.GetAsync([570]);

        Assert.Equal(1, counts.CachedCount);
    }

    [Fact]
    public async Task PlayerCounts_NoAccountRunning_IsEmpty()
    {
        _accounts.Live.Clear();

        Assert.Empty(await new PlayerCounts(_accounts, _clock).GetAsync([730]));
    }
}
