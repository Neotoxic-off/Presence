using System.Collections.Concurrent;
using SteamKit2.Internal;

namespace Presence.Steam.Progress;

/// <summary>Tasks done on Steam's community badge ("Pillar of Community").</summary>
internal sealed record CommunityBadge(int Completed, int Total);

/// <summary>A card set worth showing, with the level of the badge already crafted from it.</summary>
internal sealed record CardSetProgress(uint AppId, string Name, int? Collected, int? Total, bool Complete, int BadgeLevel);

/// <summary>Card sets of the badges pages: counts over all of them, details for the closest ones.</summary>
internal sealed record CardSetSummary(int Complete, int Partial, IReadOnlyList<CardSetProgress> Closest);

internal sealed record ProgressReport(
    int Level,
    long? Xp,
    long LevelXp,
    long NextLevelXp,
    long? XpToNextLevel,
    CommunityBadge? CommunityBadge,
    CardSetSummary? CardSets);

/// <summary>
/// Steam level, XP and card sets of an account. The badges pages come from the
/// card farmer's last read while it is younger than <see cref="PageCacheTtl"/>;
/// otherwise they are read here, a few pages at most, and kept as long.
/// </summary>
internal sealed class ProgressReader(TimeProvider clock)
{
    public const int CommunityBadgeId = 2;
    public const int MaxOwnPages = 3;
    public const int MaxBadgeLevelReads = 12;
    public static readonly TimeSpan PageCacheTtl = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan PageDelay = TimeSpan.FromSeconds(2);

    private readonly ConcurrentDictionary<string, BadgeSnapshot> _pages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The report, or null when Steam does not answer for the level.</summary>
    public async Task<ProgressReport?> ReadAsync(IProgressAccount account, CancellationToken cancellationToken)
    {
        if (await account.GetGameBadgeLevelsAsync(0).ConfigureAwait(false) is not { } levels)
        {
            return null;
        }

        int level = (int)levels.player_level;
        BadgeSnapshot? badges = await BadgesAsync(account, cancellationToken).ConfigureAwait(false);
        CPlayer_GetCommunityBadgeProgress_Response? community =
            await account.GetCommunityBadgeProgressAsync(CommunityBadgeId).ConfigureAwait(false);

        return new ProgressReport(
            level,
            badges?.Xp,
            SteamLevel.XpForLevel(level),
            SteamLevel.XpForLevel(level + 1),
            SteamLevel.XpToNextLevel(level, badges?.Xp),
            community is { quests.Count: > 0 }
                ? new CommunityBadge(community.quests.Count(quest => quest.completed), community.quests.Count)
                : null,
            badges?.CardSets is { } sets ? await CardSetsAsync(account, sets).ConfigureAwait(false) : null);
    }

    private static async Task<CardSetSummary> CardSetsAsync(IProgressAccount account, IReadOnlyList<CardSet> sets)
    {
        var distinct = sets.DistinctBy(set => set.AppId).ToList();
        List<CardSetProgress> closest = [];

        foreach (CardSet set in distinct.OrderByDescending(IsComplete).ThenByDescending(Share).Take(MaxBadgeLevelReads))
        {
            CPlayer_GetGameBadgeLevels_Response? levels = await account.GetGameBadgeLevelsAsync(set.AppId).ConfigureAwait(false);
            // Foil badges have a border colour; the regular badge is the one a set crafts.
            int badgeLevel = levels?.badges.Where(badge => badge.border_color == 0).Select(badge => badge.level).DefaultIfEmpty().Max() ?? 0;
            closest.Add(new CardSetProgress(set.AppId, set.Name, set.Collected, set.Total, IsComplete(set), badgeLevel));
        }

        int complete = distinct.Count(IsComplete);
        return new CardSetSummary(complete, distinct.Count - complete, closest);
    }

    private static bool IsComplete(CardSet set) => set.Ready || set.Collected >= set.Total;

    private static double Share(CardSet set) => set is { Collected: { } collected, Total: { } total } ? (double)collected / total : 0;

    private async Task<BadgeSnapshot?> BadgesAsync(IProgressAccount account, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        string username = account.Live.Username;

        // The farmer stops reading once no drops are left, so its copy can be old.
        if (account.FarmerBadges is { } farmed && now - farmed.ReadAt < PageCacheTtl)
        {
            return farmed;
        }

        if (_pages.TryGetValue(username, out BadgeSnapshot? cached) && now - cached.ReadAt < PageCacheTtl)
        {
            return cached;
        }

        BadgeSnapshot? read = await ReadPagesAsync(account, now, cancellationToken).ConfigureAwait(false);

        if (read is not null)
        {
            _pages[username] = read;
        }

        return read;
    }

    /// <summary>
    /// XP from page 1 and the card sets of every page; the card sets are unknown
    /// when a later page fails, so a partial read never shows as totals.
    /// shortcut: past <see cref="MaxOwnPages"/> pages the card sets are unknown unless card farming reads them all.
    /// </summary>
    private async Task<BadgeSnapshot?> ReadPagesAsync(IProgressAccount account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await account.ReadBadgePageAsync(1, cancellationToken).ConfigureAwait(false) is not { } first)
        {
            return null;
        }

        int pages = BadgePage.ParsePageCount(first);
        long? xp = BadgePage.ParseXp(first);
        List<CardSet>? sets = pages <= MaxOwnPages ? BadgePage.AddCardSets([], first) : null;

        for (int page = 2; page <= pages && sets is not null; page++)
        {
            await Task.Delay(PageDelay, clock, cancellationToken).ConfigureAwait(false);
            string? html = await account.ReadBadgePageAsync(page, cancellationToken).ConfigureAwait(false);
            sets = html is null ? null : BadgePage.AddCardSets(sets, html);
        }

        return new BadgeSnapshot(xp, sets, now);
    }
}
