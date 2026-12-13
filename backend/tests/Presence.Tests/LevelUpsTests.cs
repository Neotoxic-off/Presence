using Presence.Notifications;
using Presence.Steam;
using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class LevelUpsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-levels-").FullName;
    private readonly FakeProgressAccount _account = new();
    private readonly AccountIdStore _seen;

    public LevelUpsTests() => _seen = new AccountIdStore(Path.Combine(_directory, "levels.json"), Logger.None);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task CheckAsync_FirstRead_OnlyRecordsTheLevel()
    {
        await new LevelUps(_seen).CheckAsync(_account);

        Assert.Empty(_account.FakeLive.Notifications);
        Assert.Equal([12ul], _seen.Get("alice"));
    }

    [Fact]
    public async Task CheckAsync_LevelRose_NotifiesLevelUp()
    {
        await _seen.SetAsync("alice", [11]);

        await new LevelUps(_seen).CheckAsync(_account);

        Assert.Equal(("Level up", "Reached **level 12** on Steam.", DiscordNotifier.Green), Assert.Single(_account.FakeLive.Notifications));
        Assert.Equal([("Level", "11 → 12")], _account.FakeLive.NotificationFields[0]);
        Assert.Equal(BadgePage.UrlFor(FakeLiveAccount.Self, 1), _account.FakeLive.NotificationUrls[0]);
        Assert.Equal(("success", "Reached Steam level 12"), Assert.Single(_account.FakeLive.Events));
        Assert.Equal([12ul], _seen.Get("alice"));
    }

    [Theory]
    [InlineData(12ul)]
    [InlineData(13ul)]
    public async Task CheckAsync_SameOrLowerLevel_StaysQuiet(ulong known)
    {
        await _seen.SetAsync("alice", [known]);

        await new LevelUps(_seen).CheckAsync(_account);

        Assert.Empty(_account.FakeLive.Notifications);
    }

    [Fact]
    public async Task CheckAsync_SteamSilent_RecordsNothing()
    {
        _account.PlayerLevel = null;

        await new LevelUps(_seen).CheckAsync(_account);

        Assert.Null(_seen.Get("alice"));
    }
}
