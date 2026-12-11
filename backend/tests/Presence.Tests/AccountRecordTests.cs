using Presence.Accounts;
using Xunit;

namespace Presence.Tests;

public sealed class AccountRecordTests
{
    private static readonly AccountRecord Record = new()
    {
        Username = "alice",
        AppId = 730,
        GoalHours = 4,
        GoalHoursByApp = new Dictionary<uint, double> { [570] = 8, [440] = 0 },
    };

    [Theory]
    [InlineData(570u, 8)]
    [InlineData(730u, 4)]
    [InlineData(440u, 0)]
    [InlineData(10u, 0)]
    public void GoalFor_PrefersThePerAppGoalAndFallsBackToTheLegacyOneOnThePrimaryApp(uint appId, double expected)
    {
        Assert.Equal(expected, Record.GoalFor(appId));
    }

    [Fact]
    public void GoalFor_WithAZeroEntryForThePrimaryApp_FallsBackToTheLegacyGoal()
    {
        AccountRecord record = Record with { GoalHoursByApp = new Dictionary<uint, double> { [730] = 0 } };

        Assert.Equal(4, record.GoalFor(730));
    }

    [Theory]
    [InlineData("abc", true)]
    [InlineData("farmer_one-2", true)]
    [InlineData("ab", false)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("../x", false)]
    [InlineData("名前名前", false)]
    public void IsValidUsername_AcceptsOnlyASteamLogin(string username, bool expected)
    {
        Assert.Equal(expected, AccountRecord.IsValidUsername(username));
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void IsValidUsername_AllowsAtMost64Characters(int length, bool expected)
    {
        Assert.Equal(expected, AccountRecord.IsValidUsername(new string('a', length)));
    }
}
