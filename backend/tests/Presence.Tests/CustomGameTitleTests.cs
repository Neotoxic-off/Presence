using Presence.Api;
using Presence.Steam;
using SteamKit2;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The custom title is free text sent straight to Steam, so the API boundary
/// must reject what Steam would mangle, and the games-played list must keep
/// every real app (they carry the playtime) next to the title.
/// </summary>
public sealed class CustomGameTitleTests
{
    public static TheoryData<string?, bool, string?> Titles => new()
    {
        { null, true, null },
        { "", true, null },
        { "   ", true, null },
        { "  Idling  ", true, "Idling" },
        { new string('x', CustomGameTitle.MaxLength), true, new string('x', CustomGameTitle.MaxLength) },
        { $"  {new string('x', CustomGameTitle.MaxLength)}  ", true, new string('x', CustomGameTitle.MaxLength) },
        { new string('x', CustomGameTitle.MaxLength + 1), false, null },
        { "line\nbreak", false, null },
        { "tab\there", false, null },
        { "esc\u001b[31m", false, null },
        { "n\u0085el", false, null },
        { "Café ☕ 日本", true, "Café ☕ 日本" },
    };

    [Theory]
    [MemberData(nameof(Titles))]
    public void TryNormalize_trims_turns_blank_off_and_rejects_long_or_control_text(
        string? raw, bool valid, string? expected)
    {
        bool ok = CustomGameTitle.TryNormalize(raw, out string? title);

        Assert.Equal(valid, ok);

        if (valid)
        {
            Assert.Equal(expected, title);
        }
    }

    [Fact]
    public void Without_title_only_the_real_apps_are_announced()
    {
        CMsgClientGamesPlayed body = GamePresenceAnnouncer.BuildGamesPlayed([730, 440], null);

        Assert.Equal(new ulong[] { 730, 440 }, body.games_played.Select(game => game.game_id));
        Assert.All(body.games_played, game => Assert.True(string.IsNullOrEmpty(game.game_extra_info)));
    }

    [Fact]
    public void Title_goes_first_as_a_shortcut_and_the_real_apps_follow()
    {
        CMsgClientGamesPlayed body = GamePresenceAnnouncer.BuildGamesPlayed([730, 440], "Idling");

        GameID shortcut = new(body.games_played[0].game_id);
        Assert.Equal("Idling", body.games_played[0].game_extra_info);
        Assert.Equal(GameID.GameType.Shortcut, shortcut.AppType);
        Assert.Equal(uint.MaxValue, shortcut.ModID);
        Assert.Equal(new ulong[] { 730, 440 }, body.games_played.Skip(1).Select(game => game.game_id));
    }

    [Fact]
    public void Title_is_dropped_rather_than_an_app_when_the_list_is_full()
    {
        uint[] apps = Enumerable.Range(1, GamePresenceAnnouncer.MaxGamesPlayed).Select(id => (uint)id).ToArray();

        CMsgClientGamesPlayed body = GamePresenceAnnouncer.BuildGamesPlayed(apps, "Idling");

        Assert.Equal(apps.Select(id => (ulong)id), body.games_played.Select(game => game.game_id));
    }

    [Fact]
    public void Title_fits_next_to_the_most_apps_the_api_accepts()
    {
        // Primary app + 30 extras is the API's cap; the title takes the 32nd slot.
        uint[] apps = Enumerable.Range(1, 31).Select(id => (uint)id).ToArray();

        CMsgClientGamesPlayed body = GamePresenceAnnouncer.BuildGamesPlayed(apps, "Idling");

        Assert.Equal(GamePresenceAnnouncer.MaxGamesPlayed, body.games_played.Count);
        Assert.Equal("Idling", body.games_played[0].game_extra_info);
    }
}
