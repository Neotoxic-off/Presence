using System.Globalization;
using Presence.Steam.Insights;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>The family read-out, and above all which idled games are borrowed.</summary>
public sealed class FamilySharingTests
{
    public const ulong Lender = 76561198000000002;
    private const ulong FamilyId = 42;

    private readonly FakeLiveAccount _account = new() { IdledAppIds = [730, 440, 570] };

    [Theory]
    [InlineData(true, FamilyId)]
    [InlineData(false, 0UL)]
    public async Task ReadAsync_NotInAFamily_ReportsNoFamily(bool notMember, ulong familyId)
    {
        _account.Membership = new CFamilyGroups_GetFamilyGroupForUser_Response
        {
            is_not_member_of_any_group = notMember,
            family_groupid = familyId,
        };

        Assert.Same(FamilySharing.NotInFamily, await FamilySharing.ReadAsync(_account));
    }

    [Fact]
    public async Task ReadAsync_SteamSilent_ReturnsNull() =>
        Assert.Null(await FamilySharing.ReadAsync(_account));

    [Fact]
    public async Task ReadAsync_WithoutTheGroupInline_AsksForIt()
    {
        _account.Membership = Membership(group: null);
        _account.Group = Group("Fetched");
        _account.Library = Library();

        FamilyReport? report = await FamilySharing.ReadAsync(_account);

        Assert.Equal("Fetched", report?.Name);
    }

    [Fact]
    public async Task ReadAsync_WhenSteamDoesNotAnswerForTheSharedLibrary_ReturnsNull()
    {
        _account.Membership = Membership(group: Group("Home"));

        Assert.Null(await FamilySharing.ReadAsync(_account));
    }

    [Fact]
    public void Build_MapsMembersWithRolesAndKnownNames()
    {
        _account.Personas[Lender] = "Mum";

        FamilyReport report = FamilySharing.Build(_account, Group("Home"), null);

        Assert.Equal(
            [
                new FamilyMember(FakeLiveAccount.Self.ToString(CultureInfo.InvariantCulture), null, "child"),
                new FamilyMember(Lender.ToString(CultureInfo.InvariantCulture), "Mum", "adult"),
            ],
            report.Members);
    }

    [Theory]
    [InlineData(EFamilyGroupRole.k_EFamilyGroupRole_Adult, "adult")]
    [InlineData(EFamilyGroupRole.k_EFamilyGroupRole_Child, "child")]
    [InlineData(EFamilyGroupRole.k_EFamilyGroupRole_None, "member")]
    public void RoleOf_NamesTheRole(EFamilyGroupRole role, string expected) =>
        Assert.Equal(expected, FamilySharing.RoleOf(role));

    [Fact]
    public void Build_OnlyIdledAppsOwnedBySomeoneElseAreBorrowed()
    {
        CFamilyGroups_GetSharedLibraryApps_Response library = Library(
            (730, Lender),
            (440, FakeLiveAccount.Self),
            (10, Lender));
        CFamilyGroups_GetSharedLibraryApps_Response.SharedApp excluded = SharedApp(570, Lender);
        excluded.exclude_reason = ESharedLibraryExcludeReason.k_ESharedLibrary_LicenseExcluded;
        library.apps.Add(excluded);

        FamilyReport report = FamilySharing.Build(_account, Group("Home"), library);

        Assert.Equal(2, report.SharedAppCount);
        Assert.Equal([new BorrowedApp(730, Lender.ToString(CultureInfo.InvariantCulture))], report.BorrowedIdledApps);
    }

    internal static CFamilyGroups_GetFamilyGroupForUser_Response Membership(CFamilyGroups_GetFamilyGroup_Response? group) =>
        new() { family_groupid = FamilyId, family_group = group };

    internal static CFamilyGroups_GetFamilyGroup_Response Group(string name)
    {
        CFamilyGroups_GetFamilyGroup_Response group = new() { name = name };
        group.members.Add(new FamilyGroupMember { steamid = FakeLiveAccount.Self, role = EFamilyGroupRole.k_EFamilyGroupRole_Child });
        group.members.Add(new FamilyGroupMember { steamid = Lender, role = EFamilyGroupRole.k_EFamilyGroupRole_Adult });
        return group;
    }

    internal static CFamilyGroups_GetSharedLibraryApps_Response Library(params (uint AppId, ulong Owner)[] apps)
    {
        CFamilyGroups_GetSharedLibraryApps_Response library = new();
        library.apps.AddRange(apps.Select(app => SharedApp(app.AppId, app.Owner)));
        return library;
    }

    private static CFamilyGroups_GetSharedLibraryApps_Response.SharedApp SharedApp(uint appId, ulong owner)
    {
        CFamilyGroups_GetSharedLibraryApps_Response.SharedApp app = new() { appid = appId };
        app.owner_steamids.Add(owner);
        return app;
    }
}
