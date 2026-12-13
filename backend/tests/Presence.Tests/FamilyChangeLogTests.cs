using Presence.Notifications;
using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Serilog.Core;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

public sealed class FamilyChangeLogTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-family-").FullName;
    private readonly FakeProgressAccount _account = new();
    private readonly AccountIdStore _seen;

    public FamilyChangeLogTests()
    {
        _seen = new AccountIdStore(Path.Combine(_directory, "seen.json"), Logger.None);
        _account.FakeLive.Membership = FamilySharingTests.Membership(group: null);
        _account.FakeLive.Personas[FamilySharingTests.Lender] = "Mom";
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static CFamilyGroups_GetChangeLog_Response Log(params (ulong At, EFamilyGroupChangeLogType Type)[] changes)
    {
        CFamilyGroups_GetChangeLog_Response log = new();
        log.changes.AddRange(changes.Select(change => new CFamilyGroups_GetChangeLog_Response.Change
        {
            timestamp = change.At,
            type = change.Type,
            actor_steamid = FamilySharingTests.Lender,
        }));
        return log;
    }

    [Fact]
    public async Task CheckAsync_FirstRead_OnlyRecordsWhereTheLogStands()
    {
        _account.ChangeLog = Log((100, EFamilyGroupChangeLogType.k_JoinedFamilyGroup));

        await new FamilyChangeLog(_seen).CheckAsync(_account);

        Assert.Empty(_account.FakeLive.Notifications);
        Assert.Equal([100ul], _seen.Get("alice"));
    }

    [Fact]
    public async Task CheckAsync_NewChanges_NotifiesTheOnesWorthTellingInOrder()
    {
        await _seen.SetAsync("alice", [100]);
        _account.ChangeLog = Log(
            (300, EFamilyGroupChangeLogType.k_AccountRemoved),
            (100, EFamilyGroupChangeLogType.k_JoinedFamilyGroup),
            (200, EFamilyGroupChangeLogType.k_JoinedFamilyGroup),
            (250, EFamilyGroupChangeLogType.k_PurchaseRequested));

        await new FamilyChangeLog(_seen).CheckAsync(_account);

        Assert.Equal(
            [
                ("Family change", "Mom joined the family.", DiscordNotifier.Pink),
                ("Family change", "A member left the family (by Mom).", DiscordNotifier.Pink),
            ],
            _account.FakeLive.Notifications);
        Assert.Equal(FamilyChangeLog.FamilyUrl, _account.FakeLive.NotificationUrls[0]);
        Assert.Equal(2, _account.FakeLive.Events.Count);
        Assert.Equal([300ul], _seen.Get("alice"));
    }

    [Fact]
    public async Task CheckAsync_ManyChanges_NotifiesAtMostFive()
    {
        await _seen.SetAsync("alice", [0]);
        _account.ChangeLog = Log(Enumerable.Range(1, 8)
            .Select(at => ((ulong)at, EFamilyGroupChangeLogType.k_FamilyGroupModified))
            .ToArray());

        await new FamilyChangeLog(_seen).CheckAsync(_account);

        Assert.Equal(FamilyChangeLog.MaxNotificationsPerCheck, _account.FakeLive.Notifications.Count);
    }

    [Fact]
    public async Task CheckAsync_NotInAFamilyOrSteamSilent_DoesNothing()
    {
        _account.FakeLive.Membership = new CFamilyGroups_GetFamilyGroupForUser_Response { is_not_member_of_any_group = true };
        _account.ChangeLog = Log((100, EFamilyGroupChangeLogType.k_JoinedFamilyGroup));
        FamilyChangeLog changeLog = new(_seen);

        await changeLog.CheckAsync(_account);
        _account.FakeLive.Membership = FamilySharingTests.Membership(group: null);
        _account.ChangeLog = null;
        await changeLog.CheckAsync(_account);

        Assert.Null(_seen.Get("alice"));
    }

    [Theory]
    [InlineData(EFamilyGroupChangeLogType.k_JoinedFamilyGroup, "Mom joined the family")]
    [InlineData(EFamilyGroupChangeLogType.k_AccountRemoved, "A member left the family (by Mom)")]
    [InlineData(EFamilyGroupChangeLogType.k_AccountInvited, "Mom invited someone to the family")]
    [InlineData(EFamilyGroupChangeLogType.k_FamilyGroupModified, "Mom changed the family details")]
    [InlineData(EFamilyGroupChangeLogType.k_FamilyGroupDeleted, "Mom deleted the family")]
    [InlineData(EFamilyGroupChangeLogType.k_ParentalSettingsEnabled, "Mom changed the family's sharing or parental settings")]
    [InlineData(EFamilyGroupChangeLogType.k_ParentalSettingsDisabled, "Mom changed the family's sharing or parental settings")]
    [InlineData(EFamilyGroupChangeLogType.k_ParentalSettingsChanged, "Mom changed the family's sharing or parental settings")]
    [InlineData(EFamilyGroupChangeLogType.k_InviteCanceled, null)]
    public void Describe_SaysWhatChanged(EFamilyGroupChangeLogType type, string? expected)
    {
        Assert.Equal(expected, FamilyChangeLog.Describe(new CFamilyGroups_GetChangeLog_Response.Change { type = type }, "Mom"));
    }

    [Fact]
    public async Task CheckAsync_UnknownActor_IsAMember()
    {
        await _seen.SetAsync("alice", [0]);
        _account.FakeLive.Personas.Clear();
        _account.ChangeLog = Log((1, EFamilyGroupChangeLogType.k_JoinedFamilyGroup));

        await new FamilyChangeLog(_seen).CheckAsync(_account);

        Assert.Equal("A member joined the family.", Assert.Single(_account.FakeLive.Notifications).Description);
    }
}
