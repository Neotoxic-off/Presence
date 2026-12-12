using Presence.Accounts;
using Presence.Steam;
using Serilog.Core;
using SteamKit2;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Steam shows a custom title only when it arrives on a non-playing session:
/// a titled announce clears first, then resends after a short wait, and that
/// resend must not fire once a clear or a newer announce took over.
/// </summary>
public sealed class GamePresenceAnnouncerTests
{
    private readonly FakeChannel _channel = new();
    private readonly List<TimeSpan> _waits = [];
    private Action? _duringWait;

    private GamePresenceAnnouncer NewAnnouncer(string? title) =>
        new([730, 440], null, title, wait =>
        {
            _waits.Add(wait);
            _duringWait?.Invoke();
            return Task.CompletedTask;
        }, Logger.None);

    private IEnumerable<int> SentListSizes() => _channel.GamesPlayed.Select(body => body.games_played.Count);

    [Fact]
    public void Untitled_announce_sends_the_apps_at_once()
    {
        GamePresenceAnnouncer announcer = NewAnnouncer(null);

        announcer.Announce(_channel);

        Assert.Equal([2], SentListSizes());
        Assert.Empty(_waits);
        Assert.Equal([EPersonaState.Online], _channel.States);
    }

    [Theory]
    [InlineData(nameof(OnlineStatus.Auto), EPersonaState.Online, EPersonaState.Snooze)]
    [InlineData(nameof(OnlineStatus.Away), EPersonaState.Away, EPersonaState.Away)]
    [InlineData(nameof(OnlineStatus.Invisible), EPersonaState.Invisible, EPersonaState.Invisible)]
    [InlineData(nameof(OnlineStatus.Offline), EPersonaState.Offline, EPersonaState.Offline)]
    public void Online_status_sets_the_persona_and_the_games_are_still_played(
        string status, EPersonaState onAnnounce, EPersonaState onClear)
    {
        GamePresenceAnnouncer announcer = NewAnnouncer(null);
        announcer.SetOnlineStatus(Enum.Parse<OnlineStatus>(status));

        announcer.Announce(_channel);
        announcer.ClearPresence(_channel);

        Assert.Equal([onAnnounce, onClear], _channel.States);
        Assert.Equal([2, 0], SentListSizes());
    }

    [Fact]
    public void Titled_announce_clears_then_resends_with_the_title()
    {
        GamePresenceAnnouncer announcer = NewAnnouncer("Idling");

        announcer.Announce(_channel);

        Assert.Equal([0, 3], SentListSizes());
        Assert.Equal("Idling", _channel.GamesPlayed[1].games_played[0].game_extra_info);
        Assert.Equal([TimeSpan.FromMilliseconds(500)], _waits);
    }

    [Fact]
    public void A_clear_during_the_wait_cancels_the_titled_resend()
    {
        GamePresenceAnnouncer announcer = NewAnnouncer("Idling");
        _duringWait = () => announcer.ClearPresence(_channel);

        announcer.Announce(_channel);

        Assert.Equal([0, 0], SentListSizes());
        Assert.Equal([EPersonaState.Online, EPersonaState.Snooze], _channel.States);
    }

    [Fact]
    public void A_newer_announce_during_the_wait_wins_over_the_older_one()
    {
        GamePresenceAnnouncer announcer = NewAnnouncer("Idling");
        _duringWait = () =>
        {
            _duringWait = null;
            announcer.SetCustomTitle(null);
            announcer.Announce(_channel);
        };

        announcer.Announce(_channel);

        Assert.Equal([0, 2], SentListSizes());
    }

    [Fact]
    public void A_disconnect_during_the_wait_drops_the_resend()
    {
        GamePresenceAnnouncer announcer = NewAnnouncer("Idling");
        _duringWait = () => _channel.IsConnected = false;

        announcer.Announce(_channel);

        Assert.Equal([0], SentListSizes());
    }

    [Fact]
    public void SetApps_keeps_a_copy_of_the_callers_list()
    {
        GamePresenceAnnouncer announcer = NewAnnouncer(null);
        List<uint> live = [570];

        announcer.SetApps(live);
        live.Add(10);
        announcer.Announce(_channel);

        Assert.Equal([570u], announcer.AppIds);
        Assert.Equal([1], SentListSizes());
    }

    [Fact]
    public void Announce_WithRichPresence_UploadsTheKeysForThePrimaryApp()
    {
        GamePresenceAnnouncer announcer = NewAnnouncer(null);
        announcer.SetRichPresence(new Dictionary<string, string> { ["status"] = "In a Match", ["steam_display"] = "#Lobby" });

        announcer.Announce(_channel);

        ClientMsgProtobuf<CMsgClientRichPresenceUpload> upload = Assert.Single(_channel.RichPresence);
        KeyValue uploaded = new();
        uploaded.TryReadAsBinary(new MemoryStream(upload.Body.rich_presence_kv));
        Assert.Equal(730u, upload.ProtoHeader.routing_appid);
        Assert.Equal(
            [("status", "In a Match"), ("steam_display", "#Lobby")],
            uploaded.Children.Select(child => (child.Name, child.Value)));
    }

    [Theory]
    [MemberData(nameof(NoRichPresence))]
    public void Announce_WithoutRichPresenceOrApps_UploadsNothing(IReadOnlyDictionary<string, string>? richPresence, uint[] apps)
    {
        GamePresenceAnnouncer announcer = NewAnnouncer(null);
        announcer.SetRichPresence(richPresence);
        announcer.SetApps(apps);

        announcer.Announce(_channel);

        Assert.Empty(_channel.RichPresence);
    }

    public static TheoryData<IReadOnlyDictionary<string, string>?, uint[]> NoRichPresence() => new()
    {
        { null, [730] },
        { new Dictionary<string, string>(), [730] },
        { new Dictionary<string, string> { ["status"] = "x" }, [] },
    };

    [Fact]
    public void Announce_OnADisconnectedSteamClient_DoesNotThrow()
    {
        SteamClient client = new();
        SteamFriends friends = Assert.IsType<SteamFriends>(client.GetHandler<SteamFriends>());
        GamePresenceAnnouncer announcer = NewAnnouncer("Idling");

        Exception? thrown = Record.Exception(() =>
        {
            announcer.Announce(client, friends);
            announcer.ClearPresence(client, friends);
        });

        Assert.Null(thrown);
    }

    private sealed class FakeChannel : IPresenceChannel
    {
        public List<EPersonaState> States { get; } = [];

        public List<CMsgClientGamesPlayed> GamesPlayed { get; } = [];

        public List<ClientMsgProtobuf<CMsgClientRichPresenceUpload>> RichPresence { get; } = [];

        public bool IsConnected { get; set; } = true;

        public void SetPersonaState(EPersonaState state) => States.Add(state);

        public void Send(IClientMsg message)
        {
            if (message is ClientMsgProtobuf<CMsgClientGamesPlayed> gamesPlayed)
            {
                GamesPlayed.Add(gamesPlayed.Body);
            }

            if (message is ClientMsgProtobuf<CMsgClientRichPresenceUpload> upload)
            {
                RichPresence.Add(upload);
            }
        }
    }
}
