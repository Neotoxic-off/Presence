namespace Presence.Steam.Progress;

/// <summary>
/// Steam's level curve: each level costs 100 XP more per block of ten levels
/// (levels 0-9 cost 100 each, 10-19 cost 200 each, …).
/// </summary>
internal static class SteamLevel
{
    private const int XpPerBlock = 100;
    private const int LevelsPerBlock = 10;

    /// <summary>Total XP an account holds when it reaches <paramref name="level"/>.</summary>
    public static long XpForLevel(int level)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);

        long xp = 0;
        int fullBlocks = level / LevelsPerBlock;

        for (int block = 0; block < fullBlocks; block++)
        {
            xp += (long)LevelsPerBlock * XpPerBlock * (block + 1);
        }

        return xp + ((long)(level % LevelsPerBlock) * XpPerBlock * (fullBlocks + 1));
    }

    /// <summary>XP still needed for the next level; null when the XP is unknown.</summary>
    public static long? XpToNextLevel(int level, long? xp) =>
        xp is { } current ? Math.Max(0, XpForLevel(level + 1) - current) : null;
}
