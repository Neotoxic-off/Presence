using Presence.Notifications;
using Xunit;

namespace Presence.Tests;

/// <summary>A notification opens the account tab where its fix or its detail is.</summary>
public sealed class NotificationSectionsTests
{
    [Theory]
    [InlineData("Logon failed", "health")]
    [InlineData("Logons limited", "health")]
    [InlineData("Login expires soon", "health")]
    [InlineData("New VAC ban", "health")]
    [InlineData("New sign-in", "security")]
    [InlineData("Keys activated", "store")]
    [InlineData("Card farming done", "games")]
    [InlineData("Achievement unlocked", "achievements")]
    [InlineData("Level up", "profile")]
    [InlineData("Something new", "overview")]
    public void Of_MapsTheTitleToItsTab(string title, string expected) =>
        Assert.Equal(expected, NotificationSections.Of(title));

    [Theory]
    [InlineData("Logged off", "/accounts/al%20ice?tab=health")]
    [InlineData("Something new", "/accounts/al%20ice")]
    public void AccountUrl_AddsTheTabUnlessItIsTheOverview(string title, string expected) =>
        Assert.Equal(expected, NotificationSections.AccountUrl("al ice", title));
}
