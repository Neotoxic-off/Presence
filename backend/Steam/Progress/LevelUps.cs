using Presence.Notifications;
using Presence.Steam.Insights;

namespace Presence.Steam.Progress;

/// <summary>Tells when an account's Steam level rises; the first read of an account only records it.</summary>
internal sealed class LevelUps(AccountIdStore seen)
{
    public async Task CheckAsync(IProgressAccount account)
    {
        if (await account.GetGameBadgeLevelsAsync(0).ConfigureAwait(false) is not { } levels)
        {
            return;
        }

        ILiveAccount live = account.Live;
        ulong level = levels.player_level;
        ulong? known = seen.Get(live.Username) is { Count: > 0 } ids ? ids.Max() : null;

        if (known == level)
        {
            return;
        }

        if (known is { } before && level > before)
        {
            live.AddEvent("success", $"Reached Steam level {level}");
            live.Notify(
                "Level up",
                $"Reached **level {level}** on Steam.",
                DiscordNotifier.Green,
                [("Level", $"{before} → {level}")],
                BadgePage.UrlFor(live.SteamId, 1));
        }

        await seen.SetAsync(live.Username, [level]).ConfigureAwait(false);
    }
}
