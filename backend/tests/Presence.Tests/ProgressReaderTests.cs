using Presence.Steam;
using Presence.Steam.Progress;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

public sealed class ProgressReaderTests
{
    private readonly InstantClock _clock = new();
    private readonly FakeProgressAccount _account = new();

    private ProgressReader Reader() => new(_clock);

    private static string Page(int pageCount, string rows, long xp = 1100) =>
        $"<div class=\"profile_xp_block_xp\">XP {xp}</div>"
        + string.Concat(Enumerable.Range(2, Math.Max(0, pageCount - 1)).Select(page => $"<a class=\"pagelink\" href=\"?p={page}\">{page}</a>"))
        + rows;

    [Fact]
    public async Task ReadAsync_SteamSilentOnLevel_ReturnsNull()
    {
        _account.PlayerLevel = null;

        Assert.Null(await Reader().ReadAsync(_account, CancellationToken.None));
    }

    [Fact]
    public async Task ReadAsync_MapsLevelXpCommunityBadgeAndCardSets()
    {
        _account.PlayerLevel = 10;
        _account.BadgePages[1] = Page(1, BadgePageProgressTests.Row(440, "TF2", BadgePageProgressTests.Collected(8, 8))
            + BadgePageProgressTests.Row(570, "Dota", BadgePageProgressTests.Collected(2, 8)));
        _account.GameBadges[440] = [(1, 1), (3, 0)];
        CPlayer_GetCommunityBadgeProgress_Response community = new();
        community.quests.Add(new CPlayer_GetCommunityBadgeProgress_Response.Quest { questid = 1, completed = true });
        community.quests.Add(new CPlayer_GetCommunityBadgeProgress_Response.Quest { questid = 2, completed = false });
        _account.CommunityBadge = community;

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.NotNull(report);
        Assert.Equal((10, 1100L, 1000L, 1200L, 100L), (report.Level, report.Xp, report.LevelXp, report.NextLevelXp, report.XpToNextLevel));
        Assert.Equal(new CommunityBadge(1, 2), report.CommunityBadge);
        Assert.NotNull(report.CardSets);
        Assert.Equal((1, 1), (report.CardSets.Complete, report.CardSets.Partial));
        Assert.Equal(
            [new CardSetProgress(440, "TF2", 8, 8, true, 3), new CardSetProgress(570, "Dota", 2, 8, false, 0)],
            report.CardSets.Closest);
    }

    [Fact]
    public async Task ReadAsync_FarmerHasRead_DoesNotReadThePagesAgain()
    {
        _account.FarmerBadges = new BadgeSnapshot(1150, [new CardSet(440, "TF2", 1, 5, false)], _clock.Now);

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.Empty(_account.BadgePageReads);
        Assert.Equal(1150, report?.Xp);
        Assert.Equal(440u, Assert.Single(report?.CardSets?.Closest ?? []).AppId);
    }

    [Fact]
    public async Task ReadAsync_FarmerCopyAsOldAsTheCacheTtl_ReadsThePages()
    {
        _account.FarmerBadges = new BadgeSnapshot(1150, [], _clock.Now - ProgressReader.PageCacheTtl);
        _account.BadgePages[1] = Page(1, string.Empty, xp: 1300);

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.Equal([1], _account.BadgePageReads);
        Assert.Equal(1300, report?.Xp);
    }

    [Fact]
    public async Task ReadAsync_MoreThanThreePages_KeepsXpButReportsNoCardSets()
    {
        _account.BadgePages[1] = Page(ProgressReader.MaxOwnPages + 1, BadgePageProgressTests.Row(1, "One", BadgePageProgressTests.Collected(1, 5)));

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.Equal([1], _account.BadgePageReads);
        Assert.Equal(1100, report?.Xp);
        Assert.Null(report?.CardSets);
    }

    [Fact]
    public async Task ReadAsync_ReadsUpToThreePagesWithADelay_ThenCachesThem()
    {
        _account.BadgePages[1] = Page(3, BadgePageProgressTests.Row(1, "One", BadgePageProgressTests.Collected(1, 5)));
        _account.BadgePages[2] = BadgePageProgressTests.Row(2, "Two", BadgePageProgressTests.Collected(1, 5));
        _account.BadgePages[3] = BadgePageProgressTests.Row(3, "Three", BadgePageProgressTests.Collected(1, 5));
        ProgressReader reader = Reader();

        ProgressReport? first = await reader.ReadAsync(_account, CancellationToken.None);
        _clock.Now += ProgressReader.PageCacheTtl - TimeSpan.FromSeconds(1);
        await reader.ReadAsync(_account, CancellationToken.None);

        Assert.Equal([1, 2, 3], _account.BadgePageReads);
        Assert.Equal([ProgressReader.PageDelay, ProgressReader.PageDelay], _clock.Waits);
        Assert.Equal(3, first?.CardSets?.Partial);
    }

    [Fact]
    public async Task ReadAsync_CacheExpired_ReadsThePagesAgain()
    {
        _account.BadgePages[1] = Page(1, string.Empty);
        ProgressReader reader = Reader();

        await reader.ReadAsync(_account, CancellationToken.None);
        _clock.Now += ProgressReader.PageCacheTtl;
        await reader.ReadAsync(_account, CancellationToken.None);

        Assert.Equal([1, 1], _account.BadgePageReads);
    }

    [Fact]
    public async Task ReadAsync_FirstPageUnreadable_ReportsNoXpNorCardSets()
    {
        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.NotNull(report);
        Assert.Null(report.Xp);
        Assert.Null(report.XpToNextLevel);
        Assert.Null(report.CardSets);
        Assert.Null(report.CommunityBadge);
    }

    [Fact]
    public async Task ReadAsync_CardSetsUnknown_ReportsNoCardSets()
    {
        _account.FarmerBadges = new BadgeSnapshot(1150, null, _clock.Now);

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.NotNull(report);
        Assert.Equal(1150, report.Xp);
        Assert.Null(report.CardSets);
    }

    [Fact]
    public async Task ReadAsync_UnknownCounts_CountAsPartialAndSortLast()
    {
        _account.FarmerBadges = new BadgeSnapshot(1150, [new CardSet(440, "TF2", null, null, false), new CardSet(570, "Dota", 1, 8, false)], _clock.Now);

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.Equal((0, 2), (report?.CardSets?.Complete, report?.CardSets?.Partial));
        Assert.Equal([570u, 440u], report?.CardSets?.Closest.Select(set => set.AppId));
    }

    [Fact]
    public async Task ReadAsync_LaterPageUnreadable_KeepsXpButReportsNoCardSets()
    {
        _account.BadgePages[1] = Page(2, BadgePageProgressTests.Row(1, "One", BadgePageProgressTests.Collected(1, 5)));

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.Equal(1100, report?.Xp);
        Assert.Null(report?.CardSets);
    }

    [Fact]
    public async Task ReadAsync_ManySets_ReadsBadgeLevelsOfTheClosestOnly()
    {
        _account.FarmerBadges = new BadgeSnapshot(null, Enumerable.Range(1, 20)
            .Select(appId => new CardSet((uint)appId, $"Game {appId}", appId % 5 == 0 ? 5 : appId % 5, 5, false))
            .ToList(), _clock.Now);

        ProgressReport? report = await Reader().ReadAsync(_account, CancellationToken.None);

        Assert.Equal(ProgressReader.MaxBadgeLevelReads, report?.CardSets?.Closest.Count);
        Assert.Equal(ProgressReader.MaxBadgeLevelReads + 1, _account.BadgeLevelReads.Count);
        Assert.Equal((4, 16), (report?.CardSets?.Complete, report?.CardSets?.Partial));
    }
}
